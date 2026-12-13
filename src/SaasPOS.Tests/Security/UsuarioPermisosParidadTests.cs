using System.Text.Json;
using SaasPOS.Api.Security;

namespace SaasPOS.Tests.Security;

/// <summary>
/// Prueba de paridad: evalúa UsuarioPermisosPolicy con los casos de Fixtures/usuario-permisos-casos.json.
/// La misma tabla la consume la prueba del frontend (usuarioPermisos.paridad.test.ts), de modo que
/// si una de las dos copias de la política cambia sin la otra, falla la suite correspondiente.
/// </summary>
public class UsuarioPermisosParidadTests
{
    private sealed record Caso(
        string Nombre, string Accion, string RolActor, int IdActor,
        string RolObjetivo, int IdObjetivo, string? RolNuevo,
        bool ObjetivoEsUnicoDueno, bool Permitido, string? Codigo);

    private static List<Caso> CargarCasos()
    {
        var ruta = Path.Combine(AppContext.BaseDirectory, "Fixtures", "usuario-permisos-casos.json");
        var json = File.ReadAllText(ruta);
        var opciones = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return JsonSerializer.Deserialize<List<Caso>>(json, opciones)
            ?? throw new InvalidOperationException("No se pudo leer el archivo de casos.");
    }

    [Fact]
    public void Evaluar_CoincideConLaTablaCompartida()
    {
        var casos = CargarCasos();
        Assert.NotEmpty(casos);

        var fallos = new List<string>();
        foreach (var c in casos)
        {
            var accion = Enum.Parse<AccionUsuario>(c.Accion);
            var d = UsuarioPermisosPolicy.Evaluar(
                accion, c.RolActor, c.IdActor, c.RolObjetivo, c.IdObjetivo, c.RolNuevo, c.ObjetivoEsUnicoDueno);

            if (d.Permitido != c.Permitido || d.Codigo != c.Codigo)
                fallos.Add($"{c.Nombre}: esperado ({c.Permitido}, {c.Codigo}) y obtenido ({d.Permitido}, {d.Codigo}).");
        }

        Assert.True(fallos.Count == 0, string.Join(Environment.NewLine, fallos));
    }

    [Fact]
    public void LaTabla_CubreLosOchoCodigosDeDenegacion()
    {
        var esperados = new[]
        {
            "ACCION_NO_PERMITIDA", "AUTODESACTIVACION_NO_PERMITIDA", "CANNOT_REMOVE_OWNER",
            "CANNOT_CHANGE_OWNER_ROLE", "ASIGNAR_DUENO_NO_PERMITIDO", "GERENTE_NO_GESTIONA_DUENO",
            "GERENTE_NO_EDITA_GERENTE", "AUTOCAMBIO_ROL_NO_PERMITIDO"
        };

        var presentes = CargarCasos().Select(c => c.Codigo).Where(c => c is not null).ToHashSet();
        var faltantes = esperados.Where(e => !presentes.Contains(e)).ToList();

        Assert.True(faltantes.Count == 0, "Códigos sin caso en la tabla: " + string.Join(", ", faltantes));
    }
}
