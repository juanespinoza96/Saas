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
/// Pruebas basadas en propiedades del invariante de decremento de stock de Venta Directa.
/// Se ejecutan sobre PostgreSQL real (PostgresFixture, colección "Postgres").
/// **Validates: Requirements 7.2**
/// </summary>
[Collection("Postgres")]
public class Property8_VentaDirectaStockDecrementTests
{
    private readonly PostgresFixture _fixture;

    public Property8_VentaDirectaStockDecrementTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    private (AppDbContext db, StockService service, StockPgHarness.Escenario esc) CreateServiceWithContext(bool permiteNegativo = true)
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
    /// Propiedad 8: Para cualquier producto Venta Directa con stock inicial S y cantidad vendida Q,
    /// con PermiteVentaEnNegativo=true, tras llamar a DecrementarStockVentaDirectaAsync
    /// la CantidadFisica resultante DEBE ser igual a S - Q.
    /// **Validates: Requirements 7.2**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool VentaDirecta_DecrementEqualsExactQuantitySold(PositiveInt initialStockRaw, PositiveInt cantidadRaw)
    {
        var initialStock = (decimal)initialStockRaw.Get;
        var cantidad = (decimal)cantidadRaw.Get;

        var (db, service, esc) = CreateServiceWithContext(permiteNegativo: true);
        using (db)
        {
            var productoId = esc.BloqueBase + 100;

            // Sembrar un producto Venta Directa con stock inicial
            var producto = new Producto
            {
                Id = productoId,
                ComercioId = esc.ComercioId,
                Nombre = "Producto Test",
                TipoArticulo = "Venta Directa",
                ManejaStock = true,
                PrecioLista = 10m,
                PrecioMinimo = 5m
            };
            db.Productos.Add(producto);
            db.SaveChanges();

            var stockRecord = new StockSucursal
            {
                ProductoId = productoId,
                SucursalId = esc.SucursalId,
                CantidadFisica = initialStock,
                StockMinimo = 0
            };
            db.StockSucursal.Add(stockRecord);
            db.SaveChanges();

            // Act
            var result = service.DecrementarStockVentaDirectaAsync(
                productoId: productoId,
                sucursalId: esc.SucursalId,
                cantidad: cantidad,
                comercioId: esc.ComercioId).GetAwaiter().GetResult();

            // Con PermiteVentaEnNegativo=true, la operación siempre debe tener éxito
            if (!result.Success)
                return false;

            // Assert: CantidadFisica == initialStock - cantidad
            var updatedStock = db.StockSucursal
                .IgnoreQueryFilters()
                .First(s => s.ProductoId == productoId && s.SucursalId == esc.SucursalId);

            return updatedStock.CantidadFisica == initialStock - cantidad;
        }
    }
}
