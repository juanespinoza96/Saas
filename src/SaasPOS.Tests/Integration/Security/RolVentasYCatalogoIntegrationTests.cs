using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Domain.Entities;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Security;

/// <summary>
/// Integración de la lectura de ventas por rol (Property 12) y del catálogo de productos por rol
/// con la política CanViewCatalog real. Complementa la Property 6 (mapeador), que no ejercita
/// el endpoint ni la política. Se ejecuta sin Security__Disable*: la suite no las define.
/// **Validates: Requirements 6.4, 6.5, 6.11, 6.12, 6.13, 7.1, 7.2, 7.3, 7.4, 7.5, 7.6**
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Security")]
public class RolVentasYCatalogoIntegrationTests : IntegrationTestBase
{
    public RolVentasYCatalogoIntegrationTests(PostgresFixture fixture) : base(fixture) { }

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

    private record Escenario(
        Comercio Comercio, Sucursal Sucursal,
        Usuario Dueno, Usuario Gerente, Usuario Supervisor, Usuario Bodeguero,
        Usuario Cajero, Usuario OtroCajero,
        Venta VentaCajero, Venta VentaAjena);

    private async Task<Escenario> CrearEscenarioAsync(bool mostrarVentasAlCajero = false)
    {
        await using var db = CreateDbContext();
        var comercio = await TestDataBuilder.Comercio().ConPlan(3).CrearAsync(db);
        var sucursal = await TestDataBuilder.Sucursal().EnComercio(comercio.Id).CrearAsync(db);
        db.ConfiguracionesSucursal.Add(new ConfiguracionSucursal
        {
            SucursalId = sucursal.Id,
            MostrarVentasAlCajero = mostrarVentasAlCajero
        });
        await db.SaveChangesAsync();

        async Task<Usuario> U(string rol) => await TestDataBuilder.Usuario()
            .EnComercio(comercio.Id).EnSucursal(sucursal.Id).ConRol(rol).CrearAsync(db);

        var dueno = await U("Dueño");
        var gerente = await U("Gerente");
        var supervisor = await U("Supervisor");
        var bodeguero = await U("Bodeguero");
        var cajero = await U("Cajero");
        var otro = await U("Cajero");

        Venta NuevaVenta(int usuarioId) => new()
        {
            ComercioId = comercio.Id,
            SucursalId = sucursal.Id,
            UsuarioId = usuarioId,
            Total = 10m,
            FechaVenta = DateTime.UtcNow
        };
        var propia = NuevaVenta(cajero.Id);
        var ajena = NuevaVenta(otro.Id);
        db.Ventas.AddRange(propia, ajena);
        await db.SaveChangesAsync();

        return new Escenario(comercio, sucursal, dueno, gerente, supervisor, bodeguero, cajero, otro, propia, ajena);
    }

    private static async Task<string?> CodigoAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var c) ? c.GetString() : null;
    }

    // ── Property 12: GET ventas y GET ventas/{id} ───────────────────────────

    [DockerAvailableFact]
    public async Task Bodeguero_LeyendoVentas_Devuelve403Forbidden()
    {
        var e = await CrearEscenarioAsync();
        AuthenticateAs(e.Bodeguero.Id, e.Comercio.Id, "Bodeguero", e.Sucursal.Id);

        var lista = await Client.GetAsync("/api/tenants/ventas");
        var detalle = await Client.GetAsync($"/api/tenants/ventas/{e.VentaCajero.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, lista.StatusCode);
        Assert.Equal("FORBIDDEN", await CodigoAsync(lista));
        Assert.Equal(HttpStatusCode.Forbidden, detalle.StatusCode);
        Assert.Equal("FORBIDDEN", await CodigoAsync(detalle));
    }

    [DockerAvailableTheory]
    [InlineData("Dueño")]
    [InlineData("Gerente")]
    [InlineData("Supervisor")]
    public async Task RolesDeGestion_LeenCualquierVentaDelComercio(string rol)
    {
        var e = await CrearEscenarioAsync();
        var actor = rol switch { "Dueño" => e.Dueno, "Gerente" => e.Gerente, _ => e.Supervisor };
        AuthenticateAs(actor.Id, e.Comercio.Id, rol, e.Sucursal.Id);

        var lista = await Client.GetAsync("/api/tenants/ventas");
        var propia = await Client.GetAsync($"/api/tenants/ventas/{e.VentaCajero.Id}");
        var ajena = await Client.GetAsync($"/api/tenants/ventas/{e.VentaAjena.Id}");

        Assert.Equal(HttpStatusCode.OK, lista.StatusCode);
        Assert.Equal(HttpStatusCode.OK, propia.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ajena.StatusCode);
    }

    [DockerAvailableFact]
    public async Task Cajero_LeeSoloSusVentas_AunqueMostrarVentasAlCajeroSeaFalse()
    {
        var e = await CrearEscenarioAsync(mostrarVentasAlCajero: false);
        AuthenticateAs(e.Cajero.Id, e.Comercio.Id, "Cajero", e.Sucursal.Id);

        var r = await Client.GetAsync($"/api/tenants/ventas/{e.VentaCajero.Id}");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    [DockerAvailableFact]
    public async Task Cajero_VentaAjena_Devuelve404NotFound_YSeAudita()
    {
        var e = await CrearEscenarioAsync();
        AuthenticateAs(e.Cajero.Id, e.Comercio.Id, "Cajero", e.Sucursal.Id);

        var r = await Client.GetAsync($"/api/tenants/ventas/{e.VentaAjena.Id}");

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("NOT_FOUND", await CodigoAsync(r));

        await using var db = CreateDbContext();
        var log = await db.Set<LogAuditoria>().IgnoreQueryFilters().FirstOrDefaultAsync(l =>
            l.Accion == "AccesoDenegado" && l.TablaAfectada == "Ventas"
            && l.RegistroId == e.VentaAjena.Id.ToString() && l.ComercioId == e.Comercio.Id);
        Assert.NotNull(log);
        Assert.Equal(e.Cajero.Id, log!.UsuarioId);
    }

    [DockerAvailableFact]
    public async Task Cajero_VentaInexistente_Devuelve404NotFound_SinAuditar()
    {
        var e = await CrearEscenarioAsync();
        AuthenticateAs(e.Cajero.Id, e.Comercio.Id, "Cajero", e.Sucursal.Id);

        var r = await Client.GetAsync("/api/tenants/ventas/9999999");

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("NOT_FOUND", await CodigoAsync(r));
        await using var db = CreateDbContext();
        Assert.False(await db.Set<LogAuditoria>().IgnoreQueryFilters()
            .AnyAsync(l => l.Accion == "AccesoDenegado" && l.TablaAfectada == "Ventas"));
    }

    [DockerAvailableFact]
    public async Task Cajero_ListaVentas_ConVisibilidadDesactivada_Devuelve403VisibilityRestricted()
    {
        var e = await CrearEscenarioAsync(mostrarVentasAlCajero: false);
        AuthenticateAs(e.Cajero.Id, e.Comercio.Id, "Cajero", e.Sucursal.Id);

        var r = await Client.GetAsync("/api/tenants/ventas");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("VENTAS_VISIBILITY_RESTRICTED", await CodigoAsync(r));
    }

    [DockerAvailableFact]
    public async Task Cajero_ListaVentas_SinSucursal_Devuelve403VisibilityRestricted()
    {
        var e = await CrearEscenarioAsync(mostrarVentasAlCajero: true);
        // Token sin claim sucursal_id
        AuthenticateAs(e.Cajero.Id, e.Comercio.Id, "Cajero");

        var r = await Client.GetAsync("/api/tenants/ventas");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("VENTAS_VISIBILITY_RESTRICTED", await CodigoAsync(r));
    }

    [DockerAvailableFact]
    public async Task Cajero_ListaVentas_ConVisibilidadActivada_Devuelve200()
    {
        var e = await CrearEscenarioAsync(mostrarVentasAlCajero: true);
        AuthenticateAs(e.Cajero.Id, e.Comercio.Id, "Cajero", e.Sucursal.Id);

        var r = await Client.GetAsync("/api/tenants/ventas");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    // ── GET productos con CanViewCatalog real ───────────────────────────────

    private async Task<Escenario> CrearEscenarioConProductosAsync()
    {
        var e = await CrearEscenarioAsync();
        await using var db = CreateDbContext();
        db.Productos.AddRange(
            new Producto
            {
                ComercioId = e.Comercio.Id, Nombre = "Gaseosa", TipoArticulo = "Venta Directa",
                CostoProduccion = 3m, PrecioLista = 10m, PrecioMinimo = 5m, ManejaStock = true
            },
            new Producto
            {
                ComercioId = e.Comercio.Id, Nombre = "Azúcar", TipoArticulo = "Insumo",
                CostoProduccion = 1m, PrecioLista = 2m, PrecioMinimo = 1m, ManejaStock = true
            });
        await db.SaveChangesAsync();
        return e;
    }

    private async Task<JsonElement> GetProductosAsync()
    {
        var r = await Client.GetAsync("/api/tenants/productos");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var arr = await r.Content.ReadFromJsonAsync<JsonElement>();
        // Los Insumo nunca aparecen
        Assert.Equal(1, arr.GetArrayLength());
        Assert.Equal("Gaseosa", arr[0].GetProperty("nombre").GetString());
        return arr[0];
    }

    [DockerAvailableTheory]
    [InlineData("Dueño")]
    [InlineData("Gerente")]
    public async Task Productos_DuenoYGerente_RecibenGestionConCostoProduccion(string rol)
    {
        var e = await CrearEscenarioConProductosAsync();
        var actor = rol == "Dueño" ? e.Dueno : e.Gerente;
        AuthenticateAs(actor.Id, e.Comercio.Id, rol, e.Sucursal.Id);

        var p = await GetProductosAsync();

        Assert.True(p.TryGetProperty("costoProduccion", out var costo));
        Assert.Equal(3m, costo.GetDecimal());
        Assert.True(p.TryGetProperty("precioLista", out _));
        Assert.True(p.TryGetProperty("precioMinimo", out _));
    }

    [DockerAvailableFact]
    public async Task Productos_Cajero_RecibeVentaSinCostoProduccion()
    {
        var e = await CrearEscenarioConProductosAsync();
        AuthenticateAs(e.Cajero.Id, e.Comercio.Id, "Cajero", e.Sucursal.Id);

        var p = await GetProductosAsync();

        Assert.False(p.TryGetProperty("costoProduccion", out _));
        Assert.True(p.TryGetProperty("precioLista", out _));
    }

    [DockerAvailableFact]
    public async Task Productos_Bodeguero_RecibeInventarioSinCamposDePrecio()
    {
        var e = await CrearEscenarioConProductosAsync();
        AuthenticateAs(e.Bodeguero.Id, e.Comercio.Id, "Bodeguero", e.Sucursal.Id);

        var p = await GetProductosAsync();

        foreach (var campo in new[] { "costoProduccion", "precioLista", "precioMinimo" })
            Assert.False(p.TryGetProperty(campo, out _), $"El campo {campo} no debe exponerse al Bodeguero");
    }

    [DockerAvailableFact]
    public async Task Productos_Supervisor_Devuelve403Forbidden()
    {
        var e = await CrearEscenarioConProductosAsync();
        AuthenticateAs(e.Supervisor.Id, e.Comercio.Id, "Supervisor", e.Sucursal.Id);

        var r = await Client.GetAsync("/api/tenants/productos");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("FORBIDDEN", await CodigoAsync(r));
    }
}
