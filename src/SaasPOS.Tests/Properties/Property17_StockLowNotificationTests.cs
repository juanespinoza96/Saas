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
/// Property-based tests for stock-low notification creation.
/// Se ejecutan sobre PostgreSQL real (PostgresFixture, colección "Postgres").
/// **Validates: Requirements 7.7, 14.1**
/// </summary>
[Collection("Postgres")]
public class Property17_StockLowNotificationTests
{
    private readonly PostgresFixture _fixture;

    public Property17_StockLowNotificationTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    private (AppDbContext db, StockService service, StockPgHarness.Escenario esc) CreateServiceWithRealNotification()
    {
        // Comercio, sucursal y plan con Ids únicos por iteración
        var (db, esc) = StockPgHarness.Sembrar(_fixture, permiteNegativo: true);

        // Use REAL NotificationService backed by the same DbContext
        var emailServiceMock = new Mock<IEmailService>();
        var realNotificationService = new NotificationService(db, emailServiceMock.Object);
        var loggerMock = new Mock<ILogger<StockService>>();
        var auditServiceMock = new Mock<IAuditService>();
        var service = new StockService(db, realNotificationService, auditServiceMock.Object, loggerMock.Object);

        return (db, service, esc);
    }

    /// <summary>
    /// Property 17: For any product with StockMinimo > 0, when the Stock_Service processes a sale
    /// that causes CantidadFisica to drop below StockMinimo, a notification record SHALL be created
    /// in Notificaciones with Leida = false, and the notification SHALL be associated with the correct
    /// ComercioId, SucursalId, and ProductoId.
    /// **Validates: Requirements 7.7, 14.1**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool StockLowEvent_TriggersNotificationCreation(PositiveInt stockMinimoRaw, PositiveInt initialStockOffsetRaw, PositiveInt dropAmountRaw)
    {
        // Constrain values to avoid overflow and ensure meaningful test scenarios
        var stockMinimo = (decimal)(stockMinimoRaw.Get % 1000 + 1);
        // initialStock must be >= stockMinimo so we start above threshold
        var initialStock = stockMinimo + (decimal)(initialStockOffsetRaw.Get % 1000);
        // dropAmount must be large enough to push stock below StockMinimo
        // finalStock = initialStock - dropAmount < stockMinimo
        // dropAmount > initialStock - stockMinimo
        var minDrop = initialStock - stockMinimo + 1;
        var dropAmount = minDrop + (decimal)(dropAmountRaw.Get % 1000);

        var (db, service, esc) = CreateServiceWithRealNotification();
        using (db)
        {
            var productoId = esc.BloqueBase + 100;
            var comercioId = esc.ComercioId;
            var sucursalId = esc.SucursalId;

            // Seed product
            var producto = new Producto
            {
                Id = productoId,
                ComercioId = comercioId,
                Nombre = "Producto Test",
                TipoArticulo = "Venta Directa",
                ManejaStock = true,
                PrecioLista = 10m,
                PrecioMinimo = 5m
            };
            db.Productos.Add(producto);
            db.SaveChanges();

            // Seed stock with initial quantity above threshold
            var stockRecord = new StockSucursal
            {
                ProductoId = productoId,
                SucursalId = sucursalId,
                CantidadFisica = initialStock,
                StockMinimo = stockMinimo
            };
            db.StockSucursal.Add(stockRecord);
            db.SaveChanges();

            // Act: decrement stock by amount that drops below StockMinimo
            var result = service.DecrementarStockVentaDirectaAsync(
                productoId: productoId,
                sucursalId: sucursalId,
                cantidad: dropAmount,
                comercioId: comercioId).GetAwaiter().GetResult();

            // The operation should succeed (PermiteVentaEnNegativo = true)
            if (!result.Success)
                return false;

            // Assert: A notification was created
            var notificaciones = db.Notificaciones
                .IgnoreQueryFilters()
                .Where(n => n.ComercioId == comercioId && n.ProductoId == productoId && n.SucursalId == sucursalId)
                .ToList();

            if (notificaciones.Count != 1)
                return false;

            var notif = notificaciones[0];

            // Verify Leida = false (Req 14.1)
            if (notif.Leida != false)
                return false;

            // Verify correct associations (Req 14.1)
            if (notif.ComercioId != comercioId)
                return false;
            if (notif.SucursalId != sucursalId)
                return false;
            if (notif.ProductoId != productoId)
                return false;

            // Verify it has a meaningful Titulo and Mensaje (Req 7.7)
            if (string.IsNullOrWhiteSpace(notif.Titulo))
                return false;
            if (string.IsNullOrWhiteSpace(notif.Mensaje))
                return false;

            return true;
        }
    }
}
