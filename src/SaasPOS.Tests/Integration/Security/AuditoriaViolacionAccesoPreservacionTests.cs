using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Domain.Entities;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Security;

/// <summary>
/// Pruebas de preservación (spec fix-auditoria-violacion-acceso-por-rol, tarea 2).
/// Property 2: todo lo que NO es el bug (401, cuerpo y código del 403 FORBIDDEN, 403 COMMERCE_SUSPENDED,
/// y los pasos permitidos) debe comportarse igual antes y después de corregir la auditoría.
/// Se observaron primero sobre el código sin corregir; estas pruebas son la línea base.
/// Complementa a RouteAuthorizationMiddlewareTests (solo códigos de estado) y a
/// PoliticasPorRolIntegrationTests (FORBIDDEN de las políticas de controlador, no del middleware de rutas).
/// **Validates: Requirements 3.1, 3.2, 3.3, 3.4, 3.6**
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Security")]
public class AuditoriaViolacionAccesoPreservacionTests : IntegrationTestBase
{
    private static readonly string[] RolesPos = { "Dueño", "Gerente", "Supervisor", "Cajero", "Bodeguero" };

    public AuditoriaViolacionAccesoPreservacionTests(PostgresFixture fixture) : base(fixture) { }

    private readonly Dictionary<string, Usuario> _usuarios = new();
    private int _comercioId;
    private int _comercioSuspendidoId;
    private int _usuarioSuspendidoId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await CleanDatabaseAsync();

        await using (var db = CreateDbContext())
        {
            db.Set<Plan>().AddRange(
                new Plan { Id = 1, Nombre = "Básico", Precio = 350m, LimiteUsuarios = 2, LimiteAtributos = 2, LimiteSucursales = 1 },
                new Plan { Id = 2, Nombre = "Intermedio", Precio = 750m, LimiteUsuarios = 3, LimiteAtributos = 5, LimiteSucursales = 0 },
                new Plan { Id = 3, Nombre = "Empresarial", Precio = 1200m, LimiteUsuarios = 0, LimiteAtributos = 0, LimiteSucursales = 0 });
            await db.SaveChangesAsync();
        }

        await SeedSuperAdminAsync();

        await using var db2 = CreateDbContext();
        var comercio = await TestDataBuilder.Comercio().ConPlan(3).CrearAsync(db2);
        _comercioId = comercio.Id;
        var sucursal = await TestDataBuilder.Sucursal().EnComercio(comercio.Id).CrearAsync(db2);
        foreach (var rol in RolesPos)
        {
            _usuarios[rol] = await TestDataBuilder.Usuario()
                .EnComercio(comercio.Id).EnSucursal(sucursal.Id).ConRol(rol).CrearAsync(db2);
        }

        // Segundo comercio, que luego se marca como suspendido
        var suspendido = await TestDataBuilder.Comercio().ConPlan(3).CrearAsync(db2);
        _comercioSuspendidoId = suspendido.Id;
        var sucursalSusp = await TestDataBuilder.Sucursal().EnComercio(suspendido.Id).CrearAsync(db2);
        var cajeroSusp = await TestDataBuilder.Usuario()
            .EnComercio(suspendido.Id).EnSucursal(sucursalSusp.Id).ConRol("Cajero").CrearAsync(db2);
        _usuarioSuspendidoId = cajeroSusp.Id;
        await db2.Database.ExecuteSqlRawAsync(
            @"UPDATE ""Comercios"" SET ""Estado"" = 'Suspendido' WHERE ""Id"" = {0}", suspendido.Id);
    }

    /// <summary>Cuenta los eventos ViolacionAcceso de un usuario (con filtros de consulta ignorados).</summary>
    private async Task<int> ContarViolacionesAsync(int usuarioId)
    {
        await using var db = CreateDbContext();
        return await db.LogsAuditoria.IgnoreQueryFilters()
            .CountAsync(l => l.Accion == "ViolacionAcceso" && l.UsuarioId == usuarioId);
    }

    // ── 401 sin token (Req 3.1) ─────────────────────────────────────────────

    [DockerAvailableTheory]
    [InlineData("/api/admin/comercios")]
    [InlineData("/api/tenants/timezones")]
    public async Task SinToken_Devuelve401ConCuerpoUnauthorized(string url)
    {
        Client.DefaultRequestHeaders.Authorization = null;

        var r = await Client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("UNAUTHORIZED", body.GetProperty("code").GetString());
        Assert.Equal("No autorizado.", body.GetProperty("error").GetString());
    }

    // ── 403 FORBIDDEN por rol del middleware de rutas (Req 3.2) ─────────────

    [DockerAvailableTheory]
    [InlineData("Dueño")]
    [InlineData("Gerente")]
    [InlineData("Supervisor")]
    [InlineData("Cajero")]
    [InlineData("Bodeguero")]
    public async Task RolPos_EnRutaAdmin_Devuelve403ConCuerpoForbidden(string rol)
    {
        AuthenticateAs(_usuarios[rol].Id, _comercioId, rol);

        var r = await Client.GetAsync("/api/admin/comercios");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("FORBIDDEN", body.GetProperty("code").GetString());
        Assert.Equal("Acceso denegado. Se requiere rol SuperAdmin.", body.GetProperty("error").GetString());
    }

    [DockerAvailableFact]
    public async Task SuperAdmin_EnRutaTenants_Devuelve403ConCuerpoForbidden()
    {
        AuthenticateAs(999, 0, "SuperAdmin");

        var r = await Client.GetAsync("/api/tenants/productos");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("FORBIDDEN", body.GetProperty("code").GetString());
        Assert.Equal("Acceso denegado. Rol no autorizado para rutas de tenant.", body.GetProperty("error").GetString());
    }

    // ── 403 COMMERCE_SUSPENDED (Req 3.3) ────────────────────────────────────

    [DockerAvailableFact]
    public async Task ComercioSuspendido_EnRutaTenants_Devuelve403ConCodigoCommerceSuspended()
    {
        AuthenticateAs(_usuarioSuspendidoId, _comercioSuspendidoId, "Cajero");

        var r = await Client.GetAsync("/api/tenants/productos");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("COMMERCE_SUSPENDED", body.GetProperty("code").GetString());
        Assert.Equal("Su comercio se encuentra suspendido. Contacte al administrador de la plataforma.",
            body.GetProperty("error").GetString());
    }

    // ── Pasos permitidos, sin auditar ViolacionAcceso (Req 3.4) ─────────────

    [DockerAvailableFact]
    public async Task SuperAdmin_EnRutaAdmin_Pasa_YNoSeAudita()
    {
        AuthenticateAs(999, 0, "SuperAdmin");

        var r = await Client.GetAsync("/api/admin/comercios");

        Assert.NotEqual(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, r.StatusCode);

        // La auditoría es asíncrona: se da un margen antes de comprobar que no se registró nada
        await Task.Delay(1500);
        Assert.Equal(0, await ContarViolacionesAsync(999));
    }

    [DockerAvailableTheory]
    [InlineData("Dueño")]
    [InlineData("Gerente")]
    [InlineData("Supervisor")]
    [InlineData("Cajero")]
    [InlineData("Bodeguero")]
    public async Task RolPos_EnRutaTenants_Pasa_YNoSeAudita(string rol)
    {
        var usuario = _usuarios[rol];
        AuthenticateAs(usuario.Id, _comercioId, rol);

        // /api/tenants/timezones acepta a cualquier rol autenticado
        var r = await Client.GetAsync("/api/tenants/timezones");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);

        await Task.Delay(1000);
        Assert.Equal(0, await ContarViolacionesAsync(usuario.Id));
    }
}
