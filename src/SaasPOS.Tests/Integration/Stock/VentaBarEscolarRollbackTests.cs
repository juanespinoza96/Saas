using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.DTOs;
using SaasPOS.Domain.Entities;

namespace SaasPOS.Tests.Integration.Stock;

/// <summary>
/// Spec integridad-stock-en-ventas, tarea 2.2: prueba de exploración de la condición del bug
/// sobre CrearVentaBarEscolar. Una venta de un clic de un Ensamblado cuyo segundo ingrediente
/// no tiene stock debe dejar el estado de stock exactamente igual que antes de la petición.
/// Sobre el código actual DEBE FALLAR: no hay transacción en el flujo y la validación previa
/// del ensamblado persiste cambios intermedios (GetOrCreateStockAsync hace SaveChanges).
/// **Validates: Requirements 2.2, 6.3**
/// </summary>
[Collection("Postgres")]
public class VentaBarEscolarRollbackTests : IntegrationTestBase
{
    public VentaBarEscolarRollbackTests(PostgresFixture fixture) : base(fixture) { }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await CleanDatabaseAsync();
    }

    [DockerAvailableFact]
    public async Task CrearVentaBarEscolar_EnsambladoConSegundoIngredienteSinStock_DejaStockVentasYNotificacionesSinCambios()
    {
        // Arrange: ensamblado con dos ingredientes; el primero con stock 10 y el segundo sin fila de stock
        var (comercioId, sucursalId, usuarioId, ensambladoId, ingrediente1Id) = await SembrarEscenarioAsync();
        AuthenticateAs(usuarioId, comercioId, "Cajero");

        // Foto del estado de stock antes de la petición (todas las filas de la sucursal)
        List<(int ProductoId, decimal Cantidad)> stockAntes;
        await using (var dbAntes = CreateDbContext())
        {
            stockAntes = (await dbAntes.StockSucursal.IgnoreQueryFilters()
                    .Where(s => s.SucursalId == sucursalId)
                    .OrderBy(s => s.ProductoId)
                    .ToListAsync())
                .Select(s => (s.ProductoId, s.CantidadFisica))
                .ToList();
        }

        var request = new CrearVentaBarEscolarRequest(
            SucursalId: sucursalId,
            ProductoId: ensambladoId);

        // Act
        var response = await Client.PostAsJsonAsync("/api/tenants/ventas/bar-escolar", request);

        // Assert: 409 con código STOCK_ERROR
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var cuerpo = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("STOCK_ERROR", cuerpo.GetProperty("code").GetString());

        await using var db = CreateDbContext();

        // Assert: no existe venta ni detalles
        Assert.Equal(0, await db.Ventas.IgnoreQueryFilters().CountAsync(v => v.ComercioId == comercioId));
        Assert.Equal(0, await db.DetalleVentas.IgnoreQueryFilters().CountAsync());

        // Assert: no hay notificaciones de stock bajo
        Assert.Equal(0, await db.Notificaciones.IgnoreQueryFilters().CountAsync(n => n.ComercioId == comercioId));

        // Assert: el stock del primer ingrediente no cambió
        var stock1 = await db.StockSucursal.IgnoreQueryFilters()
            .FirstAsync(s => s.ProductoId == ingrediente1Id && s.SucursalId == sucursalId);
        Assert.Equal(10m, stock1.CantidadFisica);

        // Assert: el conjunto completo de filas de stock es idéntico al de antes (sin filas creadas)
        var stockDespues = (await db.StockSucursal.IgnoreQueryFilters()
                .Where(s => s.SucursalId == sucursalId)
                .OrderBy(s => s.ProductoId)
                .ToListAsync())
            .Select(s => (s.ProductoId, s.CantidadFisica))
            .ToList();
        Assert.Equal(stockAntes, stockDespues);
    }

    /// <summary>
    /// Siembra comercio, sucursal (EsBarEscolar = true, PermiteVentaEnNegativo = false), cajero,
    /// un ensamblado con receta de dos ingredientes: el 1 con stock 10 y el 2 sin fila de stock.
    /// </summary>
    private async Task<(int comercioId, int sucursalId, int usuarioId, int ensambladoId, int ingrediente1Id)> SembrarEscenarioAsync()
    {
        await using var context = CreateDbContext();

        var plan = new Plan { Nombre = "Plan Test", Precio = 30m, LimiteUsuarios = 10, LimiteAtributos = 5 };
        context.Planes.Add(plan);
        await context.SaveChangesAsync();

        var comercio = new Comercio
        {
            Ruc = $"TEST{Guid.NewGuid():N}"[..13],
            RazonSocial = "Comercio Test Bar Escolar Rollback",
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
            EsBarEscolar = true,
            MostrarBotonCliente = false,
            PermiteVentaEnNegativo = false,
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

        // El interruptor que gobierna el bar escolar y la venta en negativo es el de la sucursal
        context.ConfiguracionesSucursal.Add(new ConfiguracionSucursal
        {
            SucursalId = sucursal.Id,
            EsBarEscolar = true,
            MostrarBotonCliente = false,
            PermiteVentaEnNegativo = false,
            ImpresionAutomaticaTicket = false,
            PermitePrecioNegociado = false
        });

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

        var ingrediente1 = CrearProducto(comercio.Id, "Ingrediente 1", "Insumo");
        var ingrediente2 = CrearProducto(comercio.Id, "Ingrediente 2", "Insumo");
        var ensamblado = CrearProducto(comercio.Id, "Combo Escolar", "Ensamblado");
        context.Productos.AddRange(ingrediente1, ingrediente2, ensamblado);
        await context.SaveChangesAsync();

        context.RecetasProducto.AddRange(
            new RecetaProducto { ProductoFinalId = ensamblado.Id, IngredienteId = ingrediente1.Id, CantidadRequerida = 2m },
            new RecetaProducto { ProductoFinalId = ensamblado.Id, IngredienteId = ingrediente2.Id, CantidadRequerida = 1m });

        // Solo el primer ingrediente tiene fila de stock; el segundo no tiene ninguna
        context.StockSucursal.Add(
            new StockSucursal { ProductoId = ingrediente1.Id, SucursalId = sucursal.Id, CantidadFisica = 10m, StockMinimo = 1 });
        await context.SaveChangesAsync();

        return (comercio.Id, sucursal.Id, usuario.Id, ensamblado.Id, ingrediente1.Id);
    }

    private static Producto CrearProducto(int comercioId, string nombre, string tipo) => new()
    {
        ComercioId = comercioId,
        Nombre = nombre,
        TipoArticulo = tipo,
        ManejaStock = true,
        PrecioLista = 5.50m,
        PrecioMinimo = 4.00m,
        CostoProduccion = 3.00m
    };
}
