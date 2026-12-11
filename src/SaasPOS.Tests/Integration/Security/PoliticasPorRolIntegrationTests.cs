using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SaasPOS.Domain.Entities;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Security;

/// <summary>
/// Integración de las políticas con nombre de las tareas 3.1 y 3.2: por cada endpoint endurecido,
/// una respuesta permitida (rol autorizado, no 401/403) y una 403 con código FORBIDDEN (rol no autorizado).
/// Se ejecuta sin Security__Disable*: la suite no las define.
/// **Validates: Requirements 5.3, 6.1, 6.2, 6.3, 6.7, 12.8**
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Security")]
public class PoliticasPorRolIntegrationTests : IntegrationTestBase
{
    private static readonly string[] Roles = { "Dueño", "Gerente", "Supervisor", "Cajero", "Bodeguero" };

    public PoliticasPorRolIntegrationTests(PostgresFixture fixture) : base(fixture) { }

    private readonly Dictionary<string, Usuario> _usuarios = new();
    private int _comercioId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await CleanDatabaseAsync();
        await using var db = CreateDbContext();
        db.Set<Plan>().AddRange(
            new Plan { Id = 1, Nombre = "Básico", Precio = 350m, LimiteUsuarios = 2, LimiteAtributos = 2, LimiteSucursales = 1 },
            new Plan { Id = 2, Nombre = "Intermedio", Precio = 750m, LimiteUsuarios = 3, LimiteAtributos = 5, LimiteSucursales = 0 },
            new Plan { Id = 3, Nombre = "Empresarial", Precio = 1200m, LimiteUsuarios = 0, LimiteAtributos = 0, LimiteSucursales = 0 });
        await db.SaveChangesAsync();

        var comercio = await TestDataBuilder.Comercio().ConPlan(3).CrearAsync(db);
        _comercioId = comercio.Id;
        var sucursal = await TestDataBuilder.Sucursal().EnComercio(comercio.Id).CrearAsync(db);
        foreach (var rol in Roles)
        {
            _usuarios[rol] = await TestDataBuilder.Usuario()
                .EnComercio(comercio.Id).EnSucursal(sucursal.Id).ConRol(rol).CrearAsync(db);
        }
    }

    /// <summary>Endpoint, un rol permitido y un rol que debe recibir 403.</summary>
    public static IEnumerable<object[]> Casos() => new[]
    {
        // 3.1 AIController (CanUseAI: Dueño, Gerente). Health exige además solo Dueño: se usa sugerencias de chat-bi.
        new object[] { "GET", "/api/tenants/ai/chat-bi/sugerencias", "Gerente", "Cajero" },
        // 3.2 usuarios
        new object[] { "GET", "/api/tenants/usuarios", "Gerente", "Cajero" },
        new object[] { "GET", "/api/tenants/usuarios/limite", "Dueño", "Supervisor" },
        new object[] { "GET", "/api/tenants/roles-disponibles", "Gerente", "Bodeguero" },
        // receta: Dueño, Gerente, Bodeguero
        new object[] { "GET", "/api/tenants/productos/1/receta", "Bodeguero", "Cajero" },
        // clientes: Dueño, Gerente, Cajero
        new object[] { "GET", "/api/tenants/clientes", "Cajero", "Bodeguero" },
        new object[] { "GET", "/api/tenants/clientes/0999999999", "Gerente", "Supervisor" },
        // precios-volumen: Dueño, Gerente, Cajero
        new object[] { "GET", "/api/tenants/productos/1/precios-volumen", "Cajero", "Bodeguero" },
        new object[] { "GET", "/api/tenants/productos/precios-volumen", "Dueño", "Supervisor" },
    };

    [DockerAvailableTheory]
    [MemberData(nameof(Casos))]
    public async Task Endpoint_RolPermitido_NoDevuelve401Ni403(string metodo, string url, string rolPermitido, string _)
    {
        var u = _usuarios[rolPermitido];
        AuthenticateAs(u.Id, _comercioId, rolPermitido);

        var r = await Client.SendAsync(new HttpRequestMessage(new HttpMethod(metodo), url));

        Assert.NotEqual(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [DockerAvailableTheory]
    [MemberData(nameof(Casos))]
    public async Task Endpoint_RolNoAutorizado_Devuelve403ConCodigoForbidden(string metodo, string url, string _, string rolDenegado)
    {
        var u = _usuarios[rolDenegado];
        AuthenticateAs(u.Id, _comercioId, rolDenegado);

        var r = await Client.SendAsync(new HttpRequestMessage(new HttpMethod(metodo), url));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("FORBIDDEN", body.GetProperty("code").GetString());
    }

    [DockerAvailableFact]
    public async Task ZonaHorariaDeUsuario_Cajero_Devuelve403ConCodigoForbidden()
    {
        var cajero = _usuarios["Cajero"];
        AuthenticateAs(cajero.Id, _comercioId, "Cajero");

        var r = await Client.PatchAsync($"/api/tenants/usuarios/{cajero.Id}/zona-horaria",
            new StringContent("{\"zonaHoraria\":\"America/Guayaquil\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("FORBIDDEN", body.GetProperty("code").GetString());
    }

    [DockerAvailableFact]
    public async Task ZonaHorariaDeUsuario_Gerente_ActualizaCorrectamente()
    {
        var gerente = _usuarios["Gerente"];
        AuthenticateAs(gerente.Id, _comercioId, "Gerente");

        var r = await Client.PatchAsync($"/api/tenants/usuarios/{gerente.Id}/zona-horaria",
            new StringContent("{\"zonaHoraria\":\"America/Guayaquil\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    [DockerAvailableFact]
    public async Task Timezones_SinToken_Devuelve401()
    {
        Client.DefaultRequestHeaders.Authorization = null;

        var r = await Client.GetAsync("/api/tenants/timezones");

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [DockerAvailableFact]
    public async Task Timezones_ConCualquierRolAutenticado_Devuelve200()
    {
        var u = _usuarios["Bodeguero"];
        AuthenticateAs(u.Id, _comercioId, "Bodeguero");

        var r = await Client.GetAsync("/api/tenants/timezones");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }
}
