using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Domain.Entities;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Users;

/// <summary>
/// Integración de las reglas actor/objetivo sobre usuarios (Property 5) con WebApplicationFactory.
/// Se ejecuta sin Security__Disable*: la suite no las define.
/// **Validates: Requirements 9.3, 9.4, 9.5, 9.6, 9.7, 9.8, 9.9, 9.10, 9.12, 9.13, 9.14, 12.8**
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Users")]
public class UsuarioPermisosIntegrationTests : IntegrationTestBase
{
    public UsuarioPermisosIntegrationTests(PostgresFixture fixture) : base(fixture) { }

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
    }

    private record Escenario(Comercio Comercio, Usuario Dueno, Usuario Gerente, Usuario Otro);

    private async Task<Escenario> CrearEscenarioAsync(bool duenoActivo = true)
    {
        await using var db = CreateDbContext();
        var comercio = await TestDataBuilder.Comercio().ConPlan(3).CrearAsync(db);
        var sucursal = await TestDataBuilder.Sucursal().EnComercio(comercio.Id).CrearAsync(db);
        var dueno = TestDataBuilder.Usuario().EnComercio(comercio.Id).ConRol("Dueño");
        if (!duenoActivo) dueno.Inactivo();
        var d = await dueno.CrearAsync(db);
        var g = await TestDataBuilder.Usuario().EnComercio(comercio.Id).EnSucursal(sucursal.Id).ConRol("Gerente").CrearAsync(db);
        var o = await TestDataBuilder.Usuario().EnComercio(comercio.Id).EnSucursal(sucursal.Id).ConRol("Gerente").CrearAsync(db);
        return new Escenario(comercio, d, g, o);
    }

    private static StringContent Json(object o) =>
        new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json");

    private static async Task<string?> CodigoAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var c) ? c.GetString() : null;
    }

    private static object PutBody(Usuario u, string? rol = null) =>
        new { nombre = u.Nombre, email = u.Email, rol = rol ?? u.Rol, sucursalId = u.SucursalId };

    [DockerAvailableFact]
    public async Task Gerente_EditandoDueno_Devuelve403()
    {
        var e = await CrearEscenarioAsync();
        AuthenticateAs(e.Gerente.Id, e.Comercio.Id, "Gerente");

        var r = await Client.PutAsync($"/api/tenants/usuarios/{e.Dueno.Id}", Json(PutBody(e.Dueno)));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("GERENTE_NO_GESTIONA_DUENO", await CodigoAsync(r));
    }

    [DockerAvailableFact]
    public async Task Gerente_ActivandoDueno_Devuelve403_YNoModificaDatos()
    {
        var e = await CrearEscenarioAsync(duenoActivo: false);
        AuthenticateAs(e.Gerente.Id, e.Comercio.Id, "Gerente");

        var r = await Client.PatchAsync($"/api/tenants/usuarios/{e.Dueno.Id}/activar", Json(new { }));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("GERENTE_NO_GESTIONA_DUENO", await CodigoAsync(r));
        await using var db = CreateDbContext();
        Assert.False((await db.Usuarios.IgnoreQueryFilters().FirstAsync(u => u.Id == e.Dueno.Id)).Activo);
    }

    [DockerAvailableFact]
    public async Task Gerente_DesactivandoseASiMismo_Devuelve403()
    {
        var e = await CrearEscenarioAsync();
        AuthenticateAs(e.Gerente.Id, e.Comercio.Id, "Gerente");

        var r = await Client.PatchAsync($"/api/tenants/usuarios/{e.Gerente.Id}/desactivar", Json(new { }));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("AUTODESACTIVACION_NO_PERMITIDA", await CodigoAsync(r));
        await using var db = CreateDbContext();
        Assert.True((await db.Usuarios.IgnoreQueryFilters().FirstAsync(u => u.Id == e.Gerente.Id)).Activo);
    }

    [DockerAvailableFact]
    public async Task Gerente_AsignandoseRolDueno_Devuelve403_YNoCambiaElRol()
    {
        var e = await CrearEscenarioAsync();
        AuthenticateAs(e.Gerente.Id, e.Comercio.Id, "Gerente");

        var r = await Client.PutAsync($"/api/tenants/usuarios/{e.Gerente.Id}", Json(PutBody(e.Gerente, "Dueño")));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("ASIGNAR_DUENO_NO_PERMITIDO", await CodigoAsync(r));
        await using var db = CreateDbContext();
        Assert.Equal("Gerente", (await db.Usuarios.IgnoreQueryFilters().FirstAsync(u => u.Id == e.Gerente.Id)).Rol);
    }

    [DockerAvailableFact]
    public async Task Gerente_DesactivandoAlUnicoDueno_Devuelve403_CannotRemoveOwner()
    {
        var e = await CrearEscenarioAsync();
        AuthenticateAs(e.Gerente.Id, e.Comercio.Id, "Gerente");

        var r = await Client.PatchAsync($"/api/tenants/usuarios/{e.Dueno.Id}/desactivar", Json(new { }));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("CANNOT_REMOVE_OWNER", await CodigoAsync(r));
        await using var db = CreateDbContext();
        Assert.True((await db.Usuarios.IgnoreQueryFilters().FirstAsync(u => u.Id == e.Dueno.Id)).Activo);
    }

    [DockerAvailableFact]
    public async Task Gerente_CreandoUsuarioConRolDueno_Devuelve403_YAuditaLaDenegacion()
    {
        var e = await CrearEscenarioAsync();
        AuthenticateAs(e.Gerente.Id, e.Comercio.Id, "Gerente");
        var email = $"nuevo-{Guid.NewGuid():N}@test.com";

        var r = await Client.PostAsync("/api/tenants/usuarios",
            Json(new { nombre = "Nuevo", email, password = "Test123!abc", rol = "Dueño", sucursalId = (int?)null }));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("ASIGNAR_DUENO_NO_PERMITIDO", await CodigoAsync(r));

        await using var db = CreateDbContext();
        Assert.False(await db.Usuarios.IgnoreQueryFilters().AnyAsync(u => u.Email == email));

        // La denegación queda auditada con código, actor y comercio
        var log = await db.Set<LogAuditoria>().IgnoreQueryFilters()
            .FirstOrDefaultAsync(l => l.Accion == "DenegarAccionUsuario" && l.ComercioId == e.Comercio.Id);
        Assert.NotNull(log);
        Assert.Equal(e.Gerente.Id, log!.UsuarioId);
        Assert.Contains("ASIGNAR_DUENO_NO_PERMITIDO", log.ValoresNuevos);
    }
}
