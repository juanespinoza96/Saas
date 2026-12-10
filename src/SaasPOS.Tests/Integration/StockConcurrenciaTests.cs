using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Services;

namespace SaasPOS.Tests.Integration;

/// <summary>
/// Verifica sobre PostgreSQL real que el descuento de stock de venta directa es atómico:
/// con la venta en negativo desactivada, ventas concurrentes nunca dejan el stock bajo cero
/// ni venden más unidades de las existentes.
/// </summary>
[Collection("Postgres")]
public class StockConcurrenciaTests
{
    private readonly PostgresFixture _fixture;

    public StockConcurrenciaTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>Siembra un producto de venta directa con el stock indicado y devuelve su escenario.</summary>
    private (StockPgHarness.Escenario esc, int productoId) SembrarProducto(bool permiteNegativo, decimal stock)
    {
        var (db, esc) = StockPgHarness.Sembrar(_fixture, permiteNegativo);
        using (db)
        {
            var productoId = esc.BloqueBase + 100;
            db.Productos.Add(new Producto
            {
                Id = productoId,
                ComercioId = esc.ComercioId,
                Nombre = "Producto concurrente",
                TipoArticulo = "Venta Directa",
                ManejaStock = true,
                PrecioLista = 10m,
                PrecioMinimo = 5m
            });
            db.SaveChanges();

            db.StockSucursal.Add(new StockSucursal
            {
                ProductoId = productoId,
                SucursalId = esc.SucursalId,
                CantidadFisica = stock,
                StockMinimo = 0
            });
            db.SaveChanges();
            return (esc, productoId);
        }
    }

    /// <summary>Cada llamada usa su propio DbContext y StockService, como una petición HTTP independiente.</summary>
    private async Task<bool> DescontarEnScopeAsync(StockPgHarness.Escenario esc, int productoId, decimal cantidad)
    {
        await using var db = StockPgHarness.CrearContexto(_fixture, esc.ComercioId);
        var service = new StockService(
            db,
            new Mock<INotificationService>().Object,
            new Mock<IAuditService>().Object,
            new Mock<ILogger<StockService>>().Object);

        var resultado = await service.DecrementarStockVentaDirectaAsync(productoId, esc.SucursalId, cantidad, esc.ComercioId);
        return resultado.Success;
    }

    private async Task<decimal> LeerStockAsync(StockPgHarness.Escenario esc, int productoId)
    {
        await using var db = StockPgHarness.CrearContexto(_fixture, esc.ComercioId);
        return await db.StockSucursal
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.ProductoId == productoId && s.SucursalId == esc.SucursalId)
            .Select(s => s.CantidadFisica)
            .SingleAsync();
    }

    [DockerAvailableFact]
    public async Task VentasConcurrentes_SinNegativo_NuncaVendenMasQueElStock()
    {
        const int stockInicial = 5;
        const int peticiones = 40;
        const int repeticiones = 5;

        for (var i = 0; i < repeticiones; i++)
        {
            var (esc, productoId) = SembrarProducto(permiteNegativo: false, stock: stockInicial);

            // Se lanzan todas a la vez para maximizar la contención sobre la misma fila
            var inicio = new TaskCompletionSource();
            var tareas = Enumerable.Range(0, peticiones)
                .Select(_ => Task.Run(async () =>
                {
                    await inicio.Task;
                    return await DescontarEnScopeAsync(esc, productoId, 1m);
                }))
                .ToArray();

            inicio.SetResult();
            var resultados = await Task.WhenAll(tareas);

            var exitosas = resultados.Count(r => r);
            Assert.Equal(stockInicial, exitosas);
            Assert.Equal(peticiones - stockInicial, resultados.Count(r => !r));
            Assert.Equal(0m, await LeerStockAsync(esc, productoId));
        }
    }

    [DockerAvailableFact]
    public async Task VentasConcurrentes_ConNegativo_TodasPasanYElStockPuedeQuedarNegativo()
    {
        const int stockInicial = 3;
        const int peticiones = 10;

        var (esc, productoId) = SembrarProducto(permiteNegativo: true, stock: stockInicial);

        var inicio = new TaskCompletionSource();
        var tareas = Enumerable.Range(0, peticiones)
            .Select(_ => Task.Run(async () =>
            {
                await inicio.Task;
                return await DescontarEnScopeAsync(esc, productoId, 1m);
            }))
            .ToArray();

        inicio.SetResult();
        var resultados = await Task.WhenAll(tareas);

        // Ningún descuento se pierde: el UPDATE relativo suma todos los descuentos
        Assert.All(resultados, Assert.True);
        Assert.Equal(stockInicial - peticiones, await LeerStockAsync(esc, productoId));
    }

    [DockerAvailableFact]
    public async Task Descuento_ExactoAlStock_DejaCeroYSiguienteSeRechaza()
    {
        var (esc, productoId) = SembrarProducto(permiteNegativo: false, stock: 4m);

        Assert.True(await DescontarEnScopeAsync(esc, productoId, 4m));
        Assert.Equal(0m, await LeerStockAsync(esc, productoId));

        Assert.False(await DescontarEnScopeAsync(esc, productoId, 1m));
        Assert.Equal(0m, await LeerStockAsync(esc, productoId));
    }
}
