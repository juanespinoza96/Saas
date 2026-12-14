using System.Text.Json;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using SaasPOS.Application.DTOs.Results;
using SaasPOS.Application.Helpers;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Property tests de AltaDuenoService sobre EF InMemory.
/// Feature: alta-dueno-desde-superadmin, Properties 1, 3 y 4.
/// </summary>
public class AltaDuenoServicePropertyTests
{
    private const int SuperAdminId = 999;
    private const int ComercioInexistente = 9999;

    // ─── Infraestructura de prueba ─────────────────────────────────────────

    private static (AppDbContext db, AltaDuenoService service, IPasswordEncryptionService cifrado) CrearContexto(int cantidadComercios)
    {
        var tenant = new Mock<ITenantContext>();
        tenant.Setup(t => t.IsSuperAdmin).Returns(true);
        tenant.Setup(t => t.ComercioId).Returns((int?)null);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            // El alta usa una transacción; InMemory no la soporta y solo avisa.
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var db = new AppDbContext(options, tenant.Object);

        db.Planes.Add(new Plan { Id = 1, Nombre = "Básico", Precio = 50m, LimiteUsuarios = 2, LimiteAtributos = 2, LimiteSucursales = 1 });
        for (var i = 1; i <= cantidadComercios; i++)
        {
            db.Comercios.Add(new Comercio
            {
                Id = i,
                Ruc = $"{i:D13}",
                RazonSocial = $"Comercio {i}",
                PlanId = 1,
                Estado = "Activo",
                FechaRegistro = DateTime.UtcNow,
            });
        }
        db.SaveChanges();

        // Cifrado real (AES-256) con una clave de prueba en configuración en memoria.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PASSWORD_RECOVERY_ENCRYPTION_KEY"] = "clave-de-prueba-alta-dueno" })
            .Build();
        IPasswordEncryptionService cifrado = new AesPasswordEncryptionService(config);

        var service = new AltaDuenoService(
            db,
            cifrado,
            new AuditService(db),
            Mock.Of<ILogger<AltaDuenoService>>());
        return (db, service, cifrado);
    }

    private static readonly char[] Alfanumericos =
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".ToCharArray();

    private static Gen<string> GenTexto(int min, int max) =>
        from n in Gen.Choose(min, max)
        from chars in Gen.ArrayOf(n, Gen.Elements(Alfanumericos))
        select new string(chars);

    /// <summary>Par (nombre, email) válido: nombre alfanumérico y correo con formato correcto.</summary>
    private static Arbitrary<(string Nombre, string Email)> ArbEntradaValida() =>
        (from nombre in GenTexto(1, 40)
         from local in GenTexto(1, 20)
         from dominio in GenTexto(1, 15)
         select (nombre, $"{local}@{dominio}.com")).ToArbitrary();

    private static AltaDuenoResult Alta(AltaDuenoService s, int comercioId, string nombre, string email) =>
        s.CrearDuenoAsync(comercioId, nombre, email, SuperAdminId).GetAwaiter().GetResult();

    // ─── Property 1 ────────────────────────────────────────────────────────

    /// <summary>
    /// Property 1: Invariantes del alta del Dueño.
    /// **Validates: Requirements 1.1, 2.1, 2.2, 2.3, 2.4, 5.2**
    /// </summary>
    [Property(MaxTest = 100)]
    public Property Alta_ExitosaCumpleInvariantes()
    {
        return Prop.ForAll(ArbEntradaValida(), entrada =>
        {
            var (db, service, cifrado) = CrearContexto(1);
            using var _ = db;

            var resultado = Alta(service, 1, entrada.Nombre, entrada.Email);
            if (!resultado.Success || resultado.Value is null) return false;
            var temporal = resultado.Value.TempPassword;

            var usuarios = db.Usuarios.IgnoreQueryFilters().ToList();
            if (usuarios.Count != 1) return false;
            var u = usuarios[0];

            var usuarioOk = u.ComercioId == 1 && u.Rol == "Dueño" && u.Activo
                && u.SucursalId is null && u.DebeCambiarPassword
                && u.Nombre == entrada.Nombre && u.Email == entrada.Email;

            // Temporal conforme a la política, de 12 caracteres y con hash BCrypt de factor 12.
            var temporalOk = temporal.Length == 12
                && PasswordPolicy.Validate(temporal).IsValid
                && u.PasswordHash.StartsWith("$2", StringComparison.Ordinal)
                && u.PasswordHash.Substring(4, 3) == "12$"
                && BCrypt.Net.BCrypt.Verify(temporal, u.PasswordHash);

            // Una única solicitud Aprobada de 24 horas con cifrado reversible.
            var solicitudes = db.SolicitudesRecuperacion.IgnoreQueryFilters().ToList();
            if (solicitudes.Count != 1) return false;
            var s = solicitudes[0];
            var solicitudOk = s.UsuarioId == u.Id && s.Estado == "Aprobada"
                && s.AprobadoPor == SuperAdminId
                && s.FechaResolucion is not null && s.FechaExpiracion is not null
                && s.FechaExpiracion.Value - s.FechaResolucion.Value == TimeSpan.FromHours(24)
                && s.PasswordTemporalCifrada is not null
                && s.PasswordTemporalCifrada != temporal
                && cifrado.Decrypt(s.PasswordTemporalCifrada) == temporal
                && s.Id == resultado.Value.SolicitudId
                && resultado.Value.FechaExpiracion == s.FechaExpiracion;

            return usuarioOk && temporalOk && solicitudOk;
        });
    }

    // ─── Property 3 ────────────────────────────────────────────────────────

    /// <summary>
    /// Property 3: Los rechazos no tienen efectos y la unicidad se conserva.
    /// Cada paso codifica (comercio, correo): comercio 1..3 existentes o inexistente, correo de un pool de 4.
    /// **Validates: Requirements 1.3, 1.4, 1.5**
    /// </summary>
    [Property(MaxTest = 100)]
    public Property Rechazos_NoTienenEfectos_YUnicidadSeConserva()
    {
        var pasos = from n in Gen.Choose(1, 6)
                    from arr in Gen.ArrayOf(n, Gen.Choose(0, 15))
                    select arr;

        return Prop.ForAll(pasos.ToArbitrary(), secuencia =>
        {
            var (db, service, _) = CrearContexto(3);
            using var _ctx = db;

            var duenosModelo = new HashSet<int>();
            var correosModelo = new HashSet<string>();

            foreach (var paso in secuencia)
            {
                var comercioId = (paso % 4) == 3 ? ComercioInexistente : (paso % 4) + 1;
                var email = $"usuario{paso / 4}@prueba.com";

                // Resultado esperado según el modelo de referencia.
                AltaDuenoErrorCode? esperado =
                    comercioId == ComercioInexistente ? AltaDuenoErrorCode.ComercioNoEncontrado
                    : duenosModelo.Contains(comercioId) ? AltaDuenoErrorCode.DuenoYaExiste
                    : correosModelo.Contains(email) ? AltaDuenoErrorCode.EmailDuplicado
                    : null;

                var usuariosAntes = db.Usuarios.IgnoreQueryFilters().Count();
                var solicitudesAntes = db.SolicitudesRecuperacion.IgnoreQueryFilters().Count();
                var auditoriaAntes = db.LogsAuditoria.IgnoreQueryFilters().Count();

                var r = Alta(service, comercioId, "Nombre", email);

                if (esperado is null)
                {
                    if (!r.Success) return false;
                    duenosModelo.Add(comercioId);
                    correosModelo.Add(email);
                }
                else
                {
                    if (r.Success || r.ErrorCode != esperado) return false;
                    // Un rechazo no cambia usuarios, solicitudes ni auditoría.
                    if (db.Usuarios.IgnoreQueryFilters().Count() != usuariosAntes
                        || db.SolicitudesRecuperacion.IgnoreQueryFilters().Count() != solicitudesAntes
                        || db.LogsAuditoria.IgnoreQueryFilters().Count() != auditoriaAntes)
                        return false;
                }
            }

            // Estado final: a lo sumo un Dueño activo por comercio y correos sin repetir.
            var usuarios = db.Usuarios.IgnoreQueryFilters().ToList();
            var unicidadDueno = usuarios
                .Where(u => u.Rol == "Dueño" && u.Activo)
                .GroupBy(u => u.ComercioId)
                .All(g => g.Count() == 1);
            var correosUnicos = usuarios.Select(u => u.Email).Distinct().Count() == usuarios.Count;

            return unicidadDueno && correosUnicos && usuarios.Count == duenosModelo.Count;
        });
    }

    // ─── Property 4 ────────────────────────────────────────────────────────

    /// <summary>
    /// Property 4: Los registros no contienen secretos.
    /// **Validates: Requirements 2.6, 4.3**
    /// </summary>
    [Property(MaxTest = 100)]
    public Property Auditoria_NoContieneSecretos()
    {
        return Prop.ForAll(ArbEntradaValida(), entrada =>
        {
            var (db, service, _) = CrearContexto(1);
            using var _ctx = db;

            var r = Alta(service, 1, entrada.Nombre, entrada.Email);
            if (!r.Success || r.Value is null) return false;

            var u = db.Usuarios.IgnoreQueryFilters().Single();
            var cifrada = db.SolicitudesRecuperacion.IgnoreQueryFilters().Single().PasswordTemporalCifrada!;

            var log = db.LogsAuditoria.IgnoreQueryFilters().Single();
            var json = log.ValoresNuevos;
            if (string.IsNullOrEmpty(json)) return false;

            // Contiene los datos públicos del Dueño.
            using var doc = JsonDocument.Parse(json);
            var raiz = doc.RootElement;
            var publicosOk = raiz.GetProperty("Id").GetInt32() == u.Id
                && raiz.GetProperty("Nombre").GetString() == u.Nombre
                && raiz.GetProperty("Email").GetString() == u.Email
                && raiz.GetProperty("Rol").GetString() == "Dueño"
                && raiz.TryGetProperty("SucursalId", out _)
                && raiz.GetProperty("Activo").GetBoolean();

            // No contiene la temporal, el hash ni el valor cifrado (también en valores anteriores).
            var textoAuditoria = json + "|" + (log.ValoresAnteriores ?? string.Empty);
            var sinSecretos = !textoAuditoria.Contains(r.Value.TempPassword, StringComparison.Ordinal)
                && !textoAuditoria.Contains(u.PasswordHash, StringComparison.Ordinal)
                && !textoAuditoria.Contains(cifrada, StringComparison.Ordinal);

            return publicosOk && sinSecretos;
        });
    }
}
