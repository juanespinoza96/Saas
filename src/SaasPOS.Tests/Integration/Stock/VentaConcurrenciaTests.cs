using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.DTOs;
using SaasPOS.Domain.Entities;

namespace SaasPOS.Tests.Integration.Stock;

/// <summary>
/// Spec integridad-stock-en-ventas, tarea 2.4: prueba de exploración de la condición del bug (carrera).
/// Dos ventas simultáneas de 1 unidad de un producto con stock 1 y venta en negativo desactivada:
/// solo una debe registrarse (la otra recibe 409 STOCK_ERROR) y el stock final debe ser 0.
/// Sobre el código actual DEBE FALLAR: ambas lecturas ven stock 1 y la carrera permite vender de más.
/// Cada petición HTTP se atiende en su propio scope y DbContext del servidor.
/// **Validates: Requirements 3.1, 3.2, 6.2**
/// </summary>
[Collection("Postgres")]
public class VentaConcurrenciaTests : IntegrationTestBase
{
    public VentaConcurrenciaTests(PostgresFixture fixture) : base(fixture) { }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await CleanDatabaseAsync();
    }

    [DockerAvailableFact]
    public async Task CrearVenta_DosVentasSimultaneasConStock1_SoloUnaSeRegistraYStockFinalEsCero()
    {
        // Arrange: producto con stock 1, venta en negativo desactivada
        var (comercioId, sucursalId, usuarioId, productoId) = await SembrarEscenarioAsync();
        AuthenticateAs(usuarioId, comercioId, "Cajero");

        var request = new CrearVentaRequest(
            SucursalId: sucursalId,
            TipoComprobante: "Ticket Interno",
            ClienteId: null,
            Lineas: new List<LineaVentaRequest> { new(ProductoId: productoId, Cantidad: 1) });

        // Act: dos ventas lanzadas a la vez
        var respuestas = await Task.WhenAll(
            Task.Run(() => Client.PostAsJsonAsync("/api/tenants/ventas", request)),
            Task.Run(() => Client.PostAsJsonAsync("/api/tenants/ventas", request)));

        var estados = respuestas.Select(r => (int)r.StatusCode).OrderBy(s => s).ToList();
        var exitosas = respuestas.Count(r => r.IsSuccessStatusCode);
        var conflictos = respuestas.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();

        await using var db = CreateDbContext();
        var ventas = await db.Ventas.IgnoreQueryFilters().CountAsync(v => v.ComercioId == comercioId);
        var stock = await db.StockSucursal.IgnoreQueryFilters()
            .FirstAsync(s => s.ProductoId == productoId && s.SucursalId == sucursalId);

        var resumen = $"estados=[{string.Join(",", estados)}], ventas={ventas}, stockFinal={stock.CantidadFisica}";

        // Assert: exactamente una venta exitosa y una rechazada con 409 STOCK_ERROR
        Assert.True(exitosas == 1 && conflictos.Count == 1, $"Debía registrarse una sola venta; {resumen}");
        var cuerpo = await conflictos[0].Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("STOCK_ERROR", cuerpo.GetProperty("code").GetString());

        // Assert: una sola venta persistida y stock final 0
        Assert.True(ventas == 1, $"Debía existir una sola venta; {resumen}");
        Assert.True(stock.CantidadFisica == 0m, $"El stock final debía ser 0; {resumen}");
    }

    /// <summary>
    /// Spec integridad-stock-en-ventas, tarea 2.5: prueba de exploración de la condición del bug (carrera).
    /// Dos ventas simultáneas de 1 unidad con PermiteVentaEnNegativo activado en la sucursal:
    /// ambas deben registrarse y el stock final debe bajar exactamente 2 respecto al inicial.
    /// Sobre el código actual DEBE FALLAR: la lectura-modificación-escritura sin concurrencia
    /// provoca una actualización perdida y el stock baja solo 1.
    /// **Validates: Requirements 3.3, 6.4**
    /// </summary>
    [DockerAvailableFact]
    public async Task CrearVenta_DosVentasSimultaneasConNegativoActivado_StockBajaExactamenteDos()
    {
        // Arrange: stock inicial 10 con venta en negativo activada en la sucursal
        const decimal stockInicial = 10m;
        var (comercioId, sucursalId, usuarioId, productoId) =
            await SembrarEscenarioAsync(stockInicial, permiteVentaEnNegativo: true);
        AuthenticateAs(usuarioId, comercioId, "Cajero");

        var request = new CrearVentaRequest(
            SucursalId: sucursalId,
            TipoComprobante: "Ticket Interno",
            ClienteId: null,
            Lineas: new List<LineaVentaRequest> { new(ProductoId: productoId, Cantidad: 1) });

        // Act: dos ventas lanzadas a la vez, cada una en su propio scope/DbContext del servidor
        var respuestas = await Task.WhenAll(
            Task.Run(() => Client.PostAsJsonAsync("/api/tenants/ventas", request)),
            Task.Run(() => Client.PostAsJsonAsync("/api/tenants/ventas", request)));

        var estados = respuestas.Select(r => (int)r.StatusCode).OrderBy(s => s).ToList();
        var exitosas = respuestas.Count(r => r.IsSuccessStatusCode);

        await using var db = CreateDbContext();
        var ventas = await db.Ventas.IgnoreQueryFilters().CountAsync(v => v.ComercioId == comercioId);
        var stock = await db.StockSucursal.IgnoreQueryFilters()
            .FirstAsync(s => s.ProductoId == productoId && s.SucursalId == sucursalId);

        var resumen = $"estados=[{string.Join(",", estados)}], ventas={ventas}, " +
                      $"stockInicial={stockInicial}, stockFinal={stock.CantidadFisica}";

        // Assert: ambas ventas se registran y el stock baja exactamente 2
        Assert.True(exitosas == 2 && ventas == 2, $"Debían registrarse las dos ventas; {resumen}");
        Assert.True(stock.CantidadFisica == stockInicial - 2m,
            $"El stock debía bajar exactamente 2 (esperado {stockInicial - 2m}); {resumen}");
    }

    /// <summary>
    /// Siembra comercio, sucursal, cajero y un producto de venta directa.
    /// Por defecto: stock 1 y PermiteVentaEnNegativo = false.
    /// </summary>
    private async Task<(int comercioId, int sucursalId, int usuarioId, int productoId)> SembrarEscenarioAsync(
        decimal stockInicial = 1m, bool permiteVentaEnNegativo = false)
    {
        await using var context = CreateDbContext();

        var plan = new Plan { Nombre = "Plan Test", Precio = 30m, LimiteUsuarios = 10, LimiteAtributos = 5 };
        context.Planes.Add(plan);
        await context.SaveChangesAsync();

        var comercio = new Comercio
        {
            Ruc = $"TEST{Guid.NewGuid():N}"[..13],
            RazonSocial = "Comercio Test Concurrencia",
            PlanId = plan.Id,
            UsaFacturacionSRI = false,
            Activo = true,
            FechaRegistro = DateTime.UtcNow
        };
        context.Comercios.Add(comercio);
        await context.SaveChangesAsync();

        context.ConfiguracionesComercio.Add(new ConfiguracionComercio
        {
            ComercioId = comercio.Id,
            EsBarEscolar = false,
            MostrarBotonCliente = false,
            PermiteVentaEnNegativo = permiteVentaEnNegativo,
            ImpresionAutomaticaTicket = false
        });
        context.ConfiguracionesComprobante.Add(new ConfiguracionComprobante
        {
            ComercioId = comercio.Id,
            TipoComprobante = "Ticket Digital",
            Habilitado = true,
            FechaCreacion = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var sucursal = new Sucursal
        {
            ComercioId = comercio.Id,
            Nombre = "Sucursal Central",
            Direccion = "Calle Principal 123",
            Telefono = "0991234567",
            SerieFacturacion = "001-001"
        };
        context.Sucursales.Add(sucursal);
        await context.SaveChangesAsync();

        var usuario = new Usuario
        {
            ComercioId = comercio.Id,
            SucursalId = sucursal.Id,
            Nombre = "Cajero Test",
            Email = $"cajero-{Guid.NewGuid():N}@test.com",
            PasswordHash = "$2a$12$dummyhashforintegrationtests1234567890123456789",
            Rol = "Cajero",
            Activo = true
        };
        context.Usuarios.Add(usuario);

        var producto = new Producto
        {
            ComercioId = comercio.Id,
            Nombre = "Producto Unico",
            TipoArticulo = "Venta Directa",
            ManejaStock = true,
            PrecioLista = 5.50m,
            PrecioMinimo = 4.00m,
            CostoProduccion = 3.00m
        };
        context.Productos.Add(producto);
        await context.SaveChangesAsync();

        context.StockSucursal.Add(
            new StockSucursal { ProductoId = producto.Id, SucursalId = sucursal.Id, CantidadFisica = stockInicial, StockMinimo = 0 });
        await context.SaveChangesAsync();

        return (comercio.Id, sucursal.Id, usuario.Id, producto.Id);
    }
}
