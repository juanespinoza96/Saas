using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Domain.Entities;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Security;

/// <summary>
/// Prueba de exploración de la condición del bug (spec fix-auditoria-violacion-acceso-por-rol, tarea 1).
/// Property 1: ante un 403 por rol no autorizado, el evento "ViolacionAcceso" debe quedar guardado
/// en LogsAuditoria. Sobre el código SIN corregir esta prueba DEBE FALLAR: la tarea en segundo plano
/// de RouteAuthorizationMiddleware lee un HttpContext ya liberado (ObjectDisposedException) y el
/// registro nunca aparece.
/// **Validates: Requirements 1.1, 1.2, 1.3, 1.4, 2.1, 2.2, 2.3, 2.4**
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Security")]
public class AuditoriaViolacionAccesoExplorationTests : IntegrationTestBase
{
    public AuditoriaViolacionAccesoExplorationTests(PostgresFixture fixture) : base(fixture) { }

    private int _comercioId;
    private int _cajeroId;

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

        // Comercio "Sistema" y SuperAdmin (Id=999), requeridos por JtiValidationMiddleware
        await SeedSuperAdminAsync();

        // Comercio real con un Cajero, para que las FK de LogsAuditoria sean válidas
        await using var db2 = CreateDbContext();
        var comercio = await TestDataBuilder.Comercio().ConPlan(3).CrearAsync(db2);
        _comercioId = comercio.Id;
        var sucursal = await TestDataBuilder.Sucursal().EnComercio(comercio.Id).CrearAsync(db2);
        var cajero = await TestDataBuilder.Usuario()
            .EnComercio(comercio.Id).EnSucursal(sucursal.Id).ConRol("Cajero").CrearAsync(db2);
        _cajeroId = cajero.Id;
    }

    /// <summary>Sondea LogsAuditoria hasta ~8 s porque la escritura es asíncrona.</summary>
    private async Task<LogAuditoria?> EsperarRegistroAsync(int usuarioId)
    {
        for (var i = 0; i < 32; i++)
        {
            await using var db = CreateDbContext();
            var log = await db.LogsAuditoria.IgnoreQueryFilters()
                .Where(l => l.Accion == "ViolacionAcceso" && l.UsuarioId == usuarioId)
                .OrderByDescending(l => l.Id)
                .FirstOrDefaultAsync();
            if (log != null) return log;
            await Task.Delay(250);
        }
        return null;
    }

    [DockerAvailableFact]
    public async Task Cajero_EnRutaAdmin_Recibe403_YQuedaViolacionAccesoAuditada()
    {
        AuthenticateAs(_cajeroId, _comercioId, "Cajero");

        var r = await Client.GetAsync("/api/admin/comercios");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        var log = await EsperarRegistroAsync(_cajeroId);
        Assert.True(log != null,
            "No apareció el LogAuditoria 'ViolacionAcceso' del Cajero tras el sondeo (bug: ObjectDisposedException en la tarea en segundo plano).");

        Assert.Equal("Seguridad", log!.TablaAfectada);
        Assert.Equal(_cajeroId, log.UsuarioId);
        Assert.Equal(_comercioId, log.ComercioId);

        using var json = JsonDocument.Parse(log.ValoresNuevos!);
        Assert.Equal("/api/admin/comercios", json.RootElement.GetProperty("Path").GetString());
        Assert.Equal("Rol no autorizado: Cajero", json.RootElement.GetProperty("Reason").GetString());
    }

    [DockerAvailableFact]
    public async Task SuperAdmin_EnRutaTenants_Recibe403_YQuedaViolacionAccesoConComercioNull()
    {
        // comercio_id = 0 en el token: no corresponde a ningún comercio válido
        AuthenticateAs(999, 0, "SuperAdmin");

        var r = await Client.GetAsync("/api/tenants/productos");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        var log = await EsperarRegistroAsync(999);
        Assert.True(log != null,
            "No apareció el LogAuditoria 'ViolacionAcceso' del SuperAdmin tras el sondeo (bug: ObjectDisposedException / comercioId 0).");

        Assert.Equal("Seguridad", log!.TablaAfectada);
        Assert.Equal(999, log.UsuarioId);
        Assert.Null(log.ComercioId);

        using var json = JsonDocument.Parse(log.ValoresNuevos!);
        Assert.Equal("/api/tenants/productos", json.RootElement.GetProperty("Path").GetString());
        Assert.Equal("Rol no autorizado: SuperAdmin", json.RootElement.GetProperty("Reason").GetString());
    }
}
