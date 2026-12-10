using FsCheck;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;
using SaasPOS.Tests.Integration;

namespace SaasPOS.Tests.Properties;

/// <summary>
/// Property-based tests for negative stock prevention when PermiteVentaEnNegativo is FALSE.
/// Se ejecutan sobre PostgreSQL real (PostgresFixture, colección "Postgres").
/// **Validates: Requirements 7.4, 7.5**
/// </summary>
[Collection("Postgres")]
public class Property10_NegativeStockPreventionTests
{
    private readonly PostgresFixture _fixture;

    public Property10_NegativeStockPreventionTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    private (AppDbContext db, StockService service, StockPgHarness.Escenario esc) CreateService(bool permiteNegativo)
    {
        // Comercio, sucursal y plan con Ids únicos por iteración
        var (db, esc) = StockPgHarness.Sembrar(_fixture, permiteNegativo);

        var notifMock = new Mock<INotificationService>();
        var loggerMock = new Mock<ILogger<StockService>>();
        var auditMock = new Mock<IAuditService>();
        var service = new StockService(db, notifMock.Object, auditMock.Object, loggerMock.Object);

        return (db, service, esc);
    }

    /// <summary>
    /// Property A: For any Venta Directa product with stock S and sale quantity Q where Q > S,
    /// when PermiteVentaEnNegativo=FALSE, DecrementarStockVentaDirectaAsync SHALL return
    /// StockResult(false, ...) and stock SHALL remain unchanged.
    /// **Validates: Requirements 7.4**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool VentaDirecta_WhenWouldGoNegative_SaleBlocked(PositiveInt stockRaw, PositiveInt extraRaw)
    {
        var stock = (decimal)stockRaw.Get;
        var extra = (decimal)extraRaw.Get;
        var cantidad = stock + extra; // Always exceeds current stock

        var (db, service, esc) = CreateService(permiteNegativo: false);
        using (db)
        {
            var productoId = esc.BloqueBase + 100;
            var producto = new Producto
            {
                Id = productoId,
                ComercioId = esc.ComercioId,
                Nombre = "Producto VD",
                TipoArticulo = "Venta Directa",
                ManejaStock = true,
                PrecioLista = 10m,
                PrecioMinimo = 5m
            };
            db.Productos.Add(producto);
            db.SaveChanges();

            db.StockSucursal.Add(new StockSucursal
            {
                ProductoId = productoId,
                SucursalId = esc.SucursalId,
                CantidadFisica = stock,
                StockMinimo = 0
            });
            db.SaveChanges();

            // Act
            var result = service.DecrementarStockVentaDirectaAsync(
                productoId: productoId,
                sucursalId: esc.SucursalId,
                cantidad: cantidad,
                comercioId: esc.ComercioId).GetAwaiter().GetResult();

            // Assert: sale must be blocked
            if (result.Success)
                return false;

            // Assert: stock remains unchanged
            var updatedStock = db.StockSucursal
                .IgnoreQueryFilters()
                .First(s => s.ProductoId == productoId && s.SucursalId == esc.SucursalId);

            return updatedStock.CantidadFisica == stock;
        }
    }

    /// <summary>
    /// Property B: For any Venta Directa product with stock S and sale quantity Q where Q &lt;= S,
    /// when PermiteVentaEnNegativo=FALSE, sale succeeds and stock equals S - Q.
    /// **Validates: Requirements 7.4**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool VentaDirecta_WhenSufficientStock_SaleSucceeds(PositiveInt stockRaw, PositiveInt cantidadRaw)
    {
        // Ensure stock >= cantidad by using stock = stockRaw + cantidadRaw, cantidad = cantidadRaw
        var cantidad = (decimal)cantidadRaw.Get;
        var stock = (decimal)stockRaw.Get + cantidad; // stock always >= cantidad

        var (db, service, esc) = CreateService(permiteNegativo: false);
        using (db)
        {
            var productoId = esc.BloqueBase + 100;
            var producto = new Producto
            {
                Id = productoId,
                ComercioId = esc.ComercioId,
                Nombre = "Producto VD",
                TipoArticulo = "Venta Directa",
                ManejaStock = true,
                PrecioLista = 10m,
                PrecioMinimo = 5m
            };
            db.Productos.Add(producto);
            db.SaveChanges();

            db.StockSucursal.Add(new StockSucursal
            {
                ProductoId = productoId,
                SucursalId = esc.SucursalId,
                CantidadFisica = stock,
                StockMinimo = 0
            });
            db.SaveChanges();

            // Act
            var result = service.DecrementarStockVentaDirectaAsync(
                productoId: productoId,
                sucursalId: esc.SucursalId,
                cantidad: cantidad,
                comercioId: esc.ComercioId).GetAwaiter().GetResult();

            // Assert: sale must succeed
            if (!result.Success)
                return false;

            // Assert: stock == initial - cantidad
            var updatedStock = db.StockSucursal
                .IgnoreQueryFilters()
                .First(s => s.ProductoId == productoId && s.SucursalId == esc.SucursalId);

            return updatedStock.CantidadFisica == stock - cantidad;
        }
    }

    /// <summary>
    /// Property C: For any Ensamblado product where the sale would cause any ingredient's stock
    /// to go negative, when PermiteVentaEnNegativo=FALSE, DecrementarStockEnsambladoAsync SHALL
    /// return StockResult(false, ...) and ALL ingredient stocks SHALL remain unchanged.
    /// **Validates: Requirements 7.5**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool Ensamblado_WhenAnyIngredientWouldGoNegative_SaleBlocked(PositiveInt cantidadRaw)
    {
        var cantidad = (decimal)cantidadRaw.Get;

        var (db, service, esc) = CreateService(permiteNegativo: false);
        using (db)
        {
            var ensambladoId = esc.BloqueBase + 200;
            var ingrediente1Id = esc.BloqueBase + 301;
            var ingrediente2Id = esc.BloqueBase + 302;

            // Product: Ensamblado
            var ensamblado = new Producto
            {
                Id = ensambladoId,
                ComercioId = esc.ComercioId,
                Nombre = "Ensamblado Test",
                TipoArticulo = "Ensamblado",
                ManejaStock = true,
                PrecioLista = 50m,
                PrecioMinimo = 30m
            };
            db.Productos.Add(ensamblado);

            // Ingredient 1: sufficient stock (CantidadRequerida=1, stock=1000)
            var ingrediente1 = new Producto
            {
                Id = ingrediente1Id,
                ComercioId = esc.ComercioId,
                Nombre = "Ingrediente 1",
                TipoArticulo = "Insumo",
                ManejaStock = true,
                PrecioLista = 5m,
                PrecioMinimo = 3m
            };
            db.Productos.Add(ingrediente1);

            // Ingredient 2: insufficient stock (CantidadRequerida=2, stock=1 => needs 2*cantidad but only has 1)
            var ingrediente2 = new Producto
            {
                Id = ingrediente2Id,
                ComercioId = esc.ComercioId,
                Nombre = "Ingrediente 2",
                TipoArticulo = "Insumo",
                ManejaStock = true,
                PrecioLista = 3m,
                PrecioMinimo = 2m
            };
            db.Productos.Add(ingrediente2);
            db.SaveChanges();

            // Recipe entries
            db.RecetasProducto.Add(new RecetaProducto
            {
                ProductoFinalId = ensambladoId,
                IngredienteId = ingrediente1Id,
                CantidadRequerida = 1m
            });
            db.RecetasProducto.Add(new RecetaProducto
            {
                ProductoFinalId = ensambladoId,
                IngredienteId = ingrediente2Id,
                CantidadRequerida = 2m // Needs 2 * cantidad units
            });
            db.SaveChanges();

            // Stock for ingredient 1: plenty (1000 units)
            decimal stockIngrediente1 = 1000m;
            db.StockSucursal.Add(new StockSucursal
            {
                ProductoId = ingrediente1Id,
                SucursalId = esc.SucursalId,
                CantidadFisica = stockIngrediente1,
                StockMinimo = 0
            });

            // Stock for ingredient 2: only 1 unit (insufficient since needs 2*cantidad and cantidad >= 1)
            decimal stockIngrediente2 = 1m;
            db.StockSucursal.Add(new StockSucursal
            {
                ProductoId = ingrediente2Id,
                SucursalId = esc.SucursalId,
                CantidadFisica = stockIngrediente2,
                StockMinimo = 0
            });
            db.SaveChanges();

            // Act
            var result = service.DecrementarStockEnsambladoAsync(
                productoEnsambladoId: ensambladoId,
                sucursalId: esc.SucursalId,
                cantidad: cantidad,
                comercioId: esc.ComercioId).GetAwaiter().GetResult();

            // Assert: sale must be blocked
            if (result.Success)
                return false;

            // Assert: ALL ingredient stocks remain unchanged
            var stock1 = db.StockSucursal
                .IgnoreQueryFilters()
                .First(s => s.ProductoId == ingrediente1Id && s.SucursalId == esc.SucursalId);

            var stock2 = db.StockSucursal
                .IgnoreQueryFilters()
                .First(s => s.ProductoId == ingrediente2Id && s.SucursalId == esc.SucursalId);

            return stock1.CantidadFisica == stockIngrediente1
                && stock2.CantidadFisica == stockIngrediente2;
        }
    }
}
