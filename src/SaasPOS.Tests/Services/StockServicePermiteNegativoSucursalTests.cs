using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Moq;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;
using SaasPOS.Tests.Integration;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Verifica que StockService lee PermiteVentaEnNegativo de ConfiguracionesSucursal (la sucursal de la venta)
/// y que ConfiguracionesComercio.PermiteVentaEnNegativo se ignora.
/// </summary>
[Collection("Postgres")]
public class StockServicePermiteNegativoSucursalTests
{
    private readonly PostgresFixture _fixture;

    // Ids únicos por escenario (se asignan en Create); xUnit crea una instancia por prueba.
    private int SucursalId;
    private int ComercioId;
    private int ProductoId;
    private int IngredienteId;
    private int EnsambladoId;

    public StockServicePermiteNegativoSucursalTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    /// <param name="sucursalPermite">null = sin fila en ConfiguracionesSucursal.</param>
    /// <param name="comercioPermite">Valor de ConfiguracionesComercio (sin uso); null = sin fila.</param>
    private (AppDbContext db, StockService service) Create(bool? sucursalPermite, bool? comercioPermite)
    {
        // PostgreSQL real: Plan, Comercio, Sucursal y (opcional) ConfiguracionSucursal con Ids únicos
        var (db, esc) = StockPgHarness.Sembrar(_fixture, sucursalPermite);
        SucursalId = esc.SucursalId;
        ComercioId = esc.ComercioId;
        ProductoId = esc.BloqueBase + 100;
        IngredienteId = esc.BloqueBase + 200;
        EnsambladoId = esc.BloqueBase + 300;

        if (comercioPermite.HasValue)
            db.ConfiguracionesComercio.Add(new ConfiguracionComercio { ComercioId = ComercioId, PermiteVentaEnNegativo = comercioPermite.Value });

        // Venta Directa con stock 5
        db.Productos.Add(new Producto { Id = ProductoId, ComercioId = ComercioId, Nombre = "VD", TipoArticulo = "Venta Directa", ManejaStock = true, PrecioLista = 10m, PrecioMinimo = 8m });
        db.StockSucursal.Add(new StockSucursal { ProductoId = ProductoId, SucursalId = SucursalId, CantidadFisica = 5m, StockMinimo = 0m });

        // Ensamblado con un ingrediente (stock 2, receta 0.5 por unidad)
        db.Productos.Add(new Producto { Id = IngredienteId, ComercioId = ComercioId, Nombre = "Ingrediente", TipoArticulo = "Insumo", ManejaStock = true, PrecioLista = 1m, PrecioMinimo = 1m });
        db.Productos.Add(new Producto { Id = EnsambladoId, ComercioId = ComercioId, Nombre = "Ensamblado", TipoArticulo = "Ensamblado", ManejaStock = true, PrecioLista = 20m, PrecioMinimo = 15m });
        db.RecetasProducto.Add(new RecetaProducto { ProductoFinalId = EnsambladoId, IngredienteId = IngredienteId, CantidadRequerida = 0.5m });
        db.StockSucursal.Add(new StockSucursal { ProductoId = IngredienteId, SucursalId = SucursalId, CantidadFisica = 2m, StockMinimo = 0m });
        db.SaveChanges();

        var service = new StockService(
            db,
            new Mock<INotificationService>().Object,
            new Mock<IAuditService>().Object,
            new Mock<ILogger<StockService>>().Object);
        return (db, service);
    }

    [Fact]
    public async Task VentaDirecta_SucursalTrue_PermiteQuedarEnNegativo()
    {
        var (db, service) = Create(sucursalPermite: true, comercioPermite: false);

        var result = await service.DecrementarStockVentaDirectaAsync(ProductoId, SucursalId, 10m, 1);

        Assert.True(result.Success);
        Assert.Equal(-5m, db.StockSucursal.IgnoreQueryFilters().First(s => s.ProductoId == ProductoId).CantidadFisica);
    }

    [Fact]
    public async Task VentaDirecta_SucursalFalse_RechazaConStockInsuficiente()
    {
        var (db, service) = Create(sucursalPermite: false, comercioPermite: true);

        var result = await service.DecrementarStockVentaDirectaAsync(ProductoId, SucursalId, 10m, 1);

        Assert.False(result.Success);
        Assert.Equal("Stock insuficiente", result.Error);
        Assert.Equal(5m, db.StockSucursal.IgnoreQueryFilters().First(s => s.ProductoId == ProductoId).CantidadFisica);
    }

    [Fact]
    public async Task VentaDirecta_SinFilaDeSucursal_SeTrataComoFalse_AunqueComercioDigaTrue()
    {
        var (_, service) = Create(sucursalPermite: null, comercioPermite: true);

        var result = await service.DecrementarStockVentaDirectaAsync(ProductoId, SucursalId, 10m, 1);

        Assert.False(result.Success);
        Assert.Equal("Stock insuficiente", result.Error);
    }

    [Fact]
    public async Task Ensamblado_SucursalTrue_PermiteQuedarEnNegativo()
    {
        var (db, service) = Create(sucursalPermite: true, comercioPermite: false);

        // Necesita 0.5 * 5 = 2.5 y hay 2
        var result = await service.DecrementarStockEnsambladoAsync(EnsambladoId, SucursalId, 5m, 1);

        Assert.True(result.Success);
        Assert.Equal(-0.5m, db.StockSucursal.IgnoreQueryFilters().First(s => s.ProductoId == IngredienteId).CantidadFisica);
    }

    [Fact]
    public async Task Ensamblado_SucursalFalse_RechazaConStockInsuficiente_AunqueComercioDigaTrue()
    {
        var (db, service) = Create(sucursalPermite: false, comercioPermite: true);

        var result = await service.DecrementarStockEnsambladoAsync(EnsambladoId, SucursalId, 5m, 1);

        Assert.False(result.Success);
        Assert.Equal("Stock insuficiente", result.Error);
        Assert.Equal(2m, db.StockSucursal.IgnoreQueryFilters().First(s => s.ProductoId == IngredienteId).CantidadFisica);
    }
}
