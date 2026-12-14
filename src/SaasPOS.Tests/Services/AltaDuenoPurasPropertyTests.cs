using FsCheck;
using FsCheck.Xunit;
using SaasPOS.Application.Helpers;
using Xunit;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Propiedades de las funciones puras del alta del Dueño: validación de la entrada (Property 2)
/// y expiración de la temporal según la solicitud Aprobada más reciente (Property 5).
/// </summary>
public class AltaDuenoPurasPropertyTests
{
    private static readonly DateTime Base = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    #region Property 2: Validación de la entrada

    /// <summary>Referencia independiente de la regla de validación.</summary>
    private static bool Esperado(string? nombre, string? email)
    {
        var n = (nombre ?? "").Trim();
        var e = (email ?? "").Trim();
        if (n.Length == 0 || n.Length > 200 || e.Length == 0 || e.Length > 256) return false;
        var arroba = e.IndexOf('@');
        if (arroba <= 0 || e.IndexOf('@', arroba + 1) >= 0) return false;
        if (e.Any(char.IsWhiteSpace)) return false;
        var dominio = e[(arroba + 1)..];
        var punto = dominio.IndexOf('.');
        return punto > 0 && punto < dominio.Length - 1;
    }

    private static Gen<string> GenTexto(int maxLen) =>
        Gen.Elements("a", "B", "z", "@", ".", " ", "1", "-", "\t", "ñ")
            .ListOf()
            .Select(l => string.Concat(l.Take(maxLen)));

    private static Gen<string> GenEmail() => Gen.OneOf(
        GenTexto(30),
        from u in Gen.Elements("juan", "Ana.P", "x")
        from d in Gen.Elements("mail", "Dom-1")
        from t in Gen.Elements("com", "ec", "c")
        from pre in Gen.Elements("", " ", "  ")
        select $"{pre}{u}@{d}.{t}{pre}",
        Gen.Choose(240, 270).Select(n => new string('a', n - 10) + "@b.com"));

    private static Gen<string> GenNombre() => Gen.OneOf(
        GenTexto(20),
        Gen.Elements("Juan Pérez", "  Ana  ", "", "   "),
        Gen.Choose(195, 205).Select(n => new string('n', n)));

    /// <summary>
    /// Property 2: acepta si y solo si ambos son no vacíos tras recortar, con longitudes y formato válidos.
    /// **Validates: Requirements 1.6**
    /// </summary>
    [Property(MaxTest = 200)]
    public Property Validate_AceptaSiYSoloSiCumpleReglas()
    {
        var prop = Prop.ForAll(
            Arb.From(GenNombre()), Arb.From(GenEmail()),
            (string nombre, string email) =>
            {
                var r = AltaDuenoValidator.Validate(nombre, email);
                var ok = r.IsValid == Esperado(nombre, email);
                if (r.IsValid)
                    ok = ok && r.Nombre == nombre.Trim() && r.Email == email.Trim() && r.Error is null;
                else
                    ok = ok && !string.IsNullOrWhiteSpace(r.Error);
                return ok;
            });
        return prop;
    }

    /// <summary>
    /// Casos límite de longitud y valores nulos. **Validates: Requirements 1.6**
    /// </summary>
    [Fact]
    public void Validate_LimitesYNulos()
    {
        Assert.True(AltaDuenoValidator.Validate(new string('n', 200), "a@b.co").IsValid);
        Assert.False(AltaDuenoValidator.Validate(new string('n', 201), "a@b.co").IsValid);
        Assert.True(AltaDuenoValidator.Validate("N", new string('a', 250) + "@b.co").IsValid == (256 >= 250 + 5));
        Assert.False(AltaDuenoValidator.Validate("N", new string('a', 252) + "@b.co").IsValid);
        Assert.False(AltaDuenoValidator.Validate(null, "a@b.co").IsValid);
        Assert.False(AltaDuenoValidator.Validate("N", null).IsValid);
        Assert.Equal("Ana@Mail.COM", AltaDuenoValidator.Validate(" N ", " Ana@Mail.COM ").Email);
    }

    #endregion

    #region Property 5: Expiración

    private static Gen<SolicitudAprobadaInfo> GenSolicitud(int id) =>
        from res in Gen.Frequency<DateTime?>(
            Tuple.Create(1, Gen.Constant<DateTime?>(null)),
            Tuple.Create(6, Gen.Choose(0, 5).Select(h => (DateTime?)Base.AddHours(h))))
        from exp in Gen.Frequency<DateTime?>(
            Tuple.Create(1, Gen.Constant<DateTime?>(null)),
            Tuple.Create(6, Gen.Choose(-2, 8).Select(h => (DateTime?)Base.AddHours(h))))
        select new SolicitudAprobadaInfo(id, res, exp);

    private static Gen<List<SolicitudAprobadaInfo>> GenLista() =>
        Gen.Choose(0, 6).SelectMany(n =>
            Gen.Sequence(Enumerable.Range(1, n).Select(GenSolicitud))
                .Select(s => s.ToList()));

    private static SolicitudAprobadaInfo? MasReciente(List<SolicitudAprobadaInfo> l) =>
        l.Count == 0 ? null
            : l.OrderByDescending(s => s.FechaResolucion ?? DateTime.MinValue)
               .ThenByDescending(s => s.Id).First();

    /// <summary>
    /// Property 5: solo cuenta la más reciente; vacío es falso; añadir más antiguas no cambia el resultado.
    /// **Validates: Requirements 2.13, 2.14, 2.15**
    /// </summary>
    [Property(MaxTest = 200)]
    public Property EstaExpirada_DependeSoloDeLaMasReciente()
    {
        var prop = Prop.ForAll(
            Arb.From(GenLista()), Arb.From(Gen.Choose(-3, 9)), Arb.From(GenLista()),
            (List<SolicitudAprobadaInfo> lista, int horas, List<SolicitudAprobadaInfo> extra) =>
            {
                var ahora = Base.AddHours(horas);
                var m = MasReciente(lista);
                var esperado = m is { FechaExpiracion: not null } x && x.FechaExpiracion <= ahora;
                var ok = TemporalRecuperacion.EstaExpirada(lista, ahora) == esperado;

                // Se añaden solicitudes estrictamente más antiguas (Ids propios y resolución anterior)
                if (m is { FechaResolucion: not null } rec)
                {
                    var antiguas = extra.Select((s, i) => new SolicitudAprobadaInfo(
                        1000 + i, rec.FechaResolucion!.Value.AddMinutes(-1 - i), s.FechaExpiracion)).ToList();
                    ok = ok && TemporalRecuperacion.EstaExpirada(lista.Concat(antiguas), ahora) == esperado;
                }
                return ok;
            });
        return prop;
    }

    /// <summary>Casos concretos: vacío, empate por Id y expiración nula. **Validates: Requirements 2.13, 2.14, 2.15**</summary>
    [Fact]
    public void EstaExpirada_CasosConcretos()
    {
        var ahora = Base.AddHours(10);
        Assert.False(TemporalRecuperacion.EstaExpirada([], ahora));

        // Temporal antigua vencida y nueva vigente: no expirada
        Assert.False(TemporalRecuperacion.EstaExpirada(
        [
            new(1, Base, Base.AddHours(1)),
            new(2, Base.AddHours(5), Base.AddHours(29)),
        ], ahora));

        // Empate de resolución: gana el mayor Id
        Assert.True(TemporalRecuperacion.EstaExpirada(
        [
            new(1, Base, Base.AddHours(50)),
            new(2, Base, Base.AddHours(1)),
        ], ahora));

        // Expiración nula: no expirada; igual al instante: expirada
        Assert.False(TemporalRecuperacion.EstaExpirada([new(1, Base, null)], ahora));
        Assert.True(TemporalRecuperacion.EstaExpirada([new(1, Base, ahora)], ahora));
    }

    #endregion
}
