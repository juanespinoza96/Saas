using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;

namespace SaasPOS.Infrastructure.Services;

public class StockService : IStockService
{
    private readonly AppDbContext _dbContext;
    private readonly INotificationService _notificationService;
    private readonly IAuditService _auditService;
    private readonly ILogger<StockService> _logger;

    public StockService(
        AppDbContext dbContext,
        INotificationService notificationService,
        IAuditService auditService,
        ILogger<StockService> logger)
    {
        _dbContext = dbContext;
        _notificationService = notificationService;
        _auditService = auditService;
        _logger = logger;
    }

    /// <summary>
    /// Lee el interruptor "vender en negativo" de la sucursal (ConfiguracionesSucursal), que es el que
    /// edita el usuario. ConfiguracionesComercio.PermiteVentaEnNegativo quedó sin uso y se ignora.
    /// Si la sucursal no tiene fila de configuración, se trata como false.
    /// </summary>
    private async Task<bool> ObtenerPermiteVentaEnNegativoAsync(int sucursalId)
    {
        return await _dbContext.ConfiguracionesSucursal
            .IgnoreQueryFilters()
            .Where(c => c.SucursalId == sucursalId)
            .Select(c => c.PermiteVentaEnNegativo)
            .FirstOrDefaultAsync();
    }
    /// <summary>
    /// Descuenta stock con un único UPDATE atómico en la base de datos (sin leer-validar-escribir).
    /// Con la política de venta en negativo desactivada, la condición "CantidadFisica - cantidad >= 0"
    /// va dentro de la propia sentencia. Devuelve true si se aplicó el descuento (1 fila afectada).
    /// </summary>
    private async Task<bool> DescontarAtomicoAsync(
        int productoId, int sucursalId, decimal cantidad, bool permiteNegativo)
    {
        var consulta = _dbContext.StockSucursal
            .IgnoreQueryFilters()
            .Where(s => s.ProductoId == productoId && s.SucursalId == sucursalId);

        if (!permiteNegativo)
        {
            consulta = consulta.Where(s => s.CantidadFisica - cantidad >= 0);
        }

        var filas = await consulta.ExecuteUpdateAsync(
            s => s.SetProperty(x => x.CantidadFisica, x => x.CantidadFisica - cantidad));

        if (filas == 1)
        {
            // ExecuteUpdate no pasa por el change tracker: se recarga la entidad rastreada (si la hay)
            // para que el resto de la petición no lea un CantidadFisica desactualizado
            var rastreada = _dbContext.ChangeTracker.Entries<StockSucursal>()
                .FirstOrDefault(e => e.Entity.ProductoId == productoId && e.Entity.SucursalId == sucursalId);
            if (rastreada is not null)
            {
                await rastreada.ReloadAsync();
            }
        }

        return filas == 1;
    }

    /// <summary>
    /// Tras el descuento, lee el stock actual y el mínimo (sin rastreo) y crea la notificación
    /// de stock bajo si corresponde. Mismo contenido que antes del cambio.
    /// </summary>
    private async Task NotificarStockBajoSiCorrespondeAsync(
        int productoId, int sucursalId, int comercioId)
    {
        var actual = await _dbContext.StockSucursal
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.ProductoId == productoId && s.SucursalId == sucursalId)
            .Select(s => new { s.CantidadFisica, s.StockMinimo })
            .FirstOrDefaultAsync();

        if (actual is not null && actual.CantidadFisica < actual.StockMinimo)
        {
            await _notificationService.CrearNotificacionStockBajoAsync(
                comercioId, sucursalId, productoId, actual.CantidadFisica);
        }
    }

    public async Task<StockResult> DecrementarStockVentaDirectaAsync(
        int productoId, int sucursalId, decimal cantidad, int comercioId)
    {
        var permiteNegativo = await ObtenerPermiteVentaEnNegativoAsync(sucursalId);

        // Garantiza que exista la fila de stock antes del UPDATE condicionado
        await GetOrCreateStockAsync(productoId, sucursalId);

        if (!await DescontarAtomicoAsync(productoId, sucursalId, cantidad, permiteNegativo))
        {
            return new StockResult(false, "Stock insuficiente");
        }

        await NotificarStockBajoSiCorrespondeAsync(productoId, sucursalId, comercioId);

        return new StockResult(true);
    }

    public async Task<StockResult> DecrementarStockEnsambladoAsync(
        int productoEnsambladoId, int sucursalId, decimal cantidad, int comercioId)
    {
        var recetas = await _dbContext.RecetasProducto
            .IgnoreQueryFilters()
            .Where(r => r.ProductoFinalId == productoEnsambladoId)
            .ToListAsync();

        if (recetas.Count == 0)
        {
            return new StockResult(false, "No recipe defined");
        }

        var permiteNegativo = await ObtenerPermiteVentaEnNegativoAsync(sucursalId);

        // Prevalida que todos los ingredientes tengan stock suficiente
        if (!permiteNegativo)
        {
            foreach (var receta in recetas)
            {
                var cantidadRequerida = receta.CantidadRequerida * cantidad;
                var stock = await GetOrCreateStockAsync(receta.IngredienteId, sucursalId);

                if ((stock.CantidadFisica - cantidadRequerida) < 0)
                {
                    return new StockResult(false, "Stock insuficiente");
                }
            }
        }

        // Solo abre transacción propia si no hay una externa activa (la de la venta);
        // con la externa, el commit y el rollback los hace quien la abrió
        var transaction = _dbContext.Database.CurrentTransaction is null
            ? await _dbContext.Database.BeginTransactionAsync()
            : null;
        try
        {
            foreach (var receta in recetas)
            {
                var cantidadRequerida = receta.CantidadRequerida * cantidad;
                await GetOrCreateStockAsync(receta.IngredienteId, sucursalId);

                // UPDATE condicionado: la garantía real frente a ventas simultáneas
                if (!await DescontarAtomicoAsync(receta.IngredienteId, sucursalId, cantidadRequerida, permiteNegativo))
                {
                    // Con transacción propia revierte los ingredientes ya descontados;
                    // con la externa lo hace el controlador al recibir Success = false
                    if (transaction is not null) await transaction.RollbackAsync();
                    return new StockResult(false, "Stock insuficiente");
                }

                await NotificarStockBajoSiCorrespondeAsync(receta.IngredienteId, sucursalId, comercioId);
            }

            if (transaction is not null) await transaction.CommitAsync();
        }
        catch (Exception ex)
        {
            if (transaction is not null) await transaction.RollbackAsync();
            _logger.LogError(ex, "Error decrementing stock for ensamblado ProductoId={ProductoId}", productoEnsambladoId);
            return new StockResult(false, "Error al actualizar stock");
        }
        finally
        {
            if (transaction is not null) await transaction.DisposeAsync();
        }

        return new StockResult(true);
    }

    public async Task<decimal> GetCantidadFisicaAsync(int productoId, int sucursalId)
    {
        var stock = await _dbContext.StockSucursal
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.ProductoId == productoId && s.SucursalId == sucursalId);

        return stock?.CantidadFisica ?? 0;
    }

    public async Task AjustarStockAsync(int productoId, int sucursalId, decimal nuevaCantidad, int usuarioId, int comercioId)
    {
        var stock = await GetOrCreateStockAsync(productoId, sucursalId);
        var cantidadAnterior = stock.CantidadFisica;
        stock.CantidadFisica = nuevaCantidad;
        await _dbContext.SaveChangesAsync();

        // Req 15.1: Registro de auditoría del ajuste de stock
        await _auditService.RegistrarAsync(
            comercioId,
            usuarioId,
            "AjustarStock",
            "StockSucursal",
            stock.Id.ToString(),
            new { ProductoId = productoId, SucursalId = sucursalId, CantidadFisica = cantidadAnterior },
            new { ProductoId = productoId, SucursalId = sucursalId, CantidadFisica = nuevaCantidad });
    }

    public async Task<bool> ValidarStockDisponibleAsync(
        int productoId, int sucursalId, decimal cantidadRequerida, bool permiteNegativo)
    {
        if (permiteNegativo)
            return true;

        var stock = await _dbContext.StockSucursal
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.ProductoId == productoId && s.SucursalId == sucursalId);

        var cantidadActual = stock?.CantidadFisica ?? 0;
        return (cantidadActual - cantidadRequerida) >= 0;
    }

    private async Task<StockSucursal> GetOrCreateStockAsync(int productoId, int sucursalId)
    {
        var stock = await _dbContext.StockSucursal
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.ProductoId == productoId && s.SucursalId == sucursalId);

        if (stock is null)
        {
            // Crea la fila con INSERT ... ON CONFLICT DO NOTHING en lugar de Add + SaveChanges:
            // no guarda el change tracker (no rompe la atomicidad de la transacción externa)
            // y tolera que otra venta simultánea cree la misma fila (P9). Participa en la
            // transacción activa, por lo que se revierte junto con la venta.
            await _dbContext.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""StockSucursal"" (""ProductoId"", ""SucursalId"", ""CantidadFisica"", ""StockMinimo"")
                VALUES ({productoId}, {sucursalId}, 0, 0)
                ON CONFLICT (""ProductoId"", ""SucursalId"") DO NOTHING");

            stock = await _dbContext.StockSucursal
                .IgnoreQueryFilters()
                .FirstAsync(s => s.ProductoId == productoId && s.SucursalId == sucursalId);
        }

        return stock;
    }
}
