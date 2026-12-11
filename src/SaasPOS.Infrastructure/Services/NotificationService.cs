using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.Helpers;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;

namespace SaasPOS.Infrastructure.Services;

public class NotificationService : INotificationService
{
    private readonly AppDbContext _dbContext;
    private readonly IEmailService _emailService;

    public NotificationService(AppDbContext dbContext, IEmailService emailService)
    {
        _dbContext = dbContext;
        _emailService = emailService;
    }

    /// <summary>
    /// Req 14.1: Crea una notificación de stock bajo cuando CantidadFisica cae por debajo de StockMinimo.
    /// </summary>
    public async Task CrearNotificacionStockBajoAsync(
        int comercioId, int sucursalId, int productoId, decimal cantidadActual)
    {
        var producto = await _dbContext.Productos
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => p.Id == productoId);

        var nombreProducto = producto?.Nombre ?? $"Producto #{productoId}";

        var notificacion = new Notificacion
        {
            ComercioId = comercioId,
            SucursalId = sucursalId,
            ProductoId = productoId,
            Titulo = "Stock bajo",
            Mensaje = $"El producto '{nombreProducto}' tiene stock bajo: {cantidadActual} unidades.",
            Leida = false,
            TipoNotificacion = TiposNotificacion.StockBajo,
            FechaEmision = DateTime.UtcNow
        };

        // No abre transacción propia: cuando se invoca desde una venta, este SaveChanges y el del
        // correo participan en la Transaccion_Venta abierta por el controlador (mismo DbContext
        // Scoped), así que la notificación y el correo se revierten junto con la venta (P7).
        _dbContext.Notificaciones.Add(notificacion);
        await _dbContext.SaveChangesAsync();

        // Req 14.5: También encola un correo al Gerente por la notificación de stock bajo
        var gerenteEmail = await _dbContext.Usuarios
            .IgnoreQueryFilters()
            .Where(u => u.ComercioId == comercioId && u.Rol == "Gerente" && u.Activo)
            .Select(u => u.Email)
            .FirstOrDefaultAsync();

        if (gerenteEmail != null)
        {
            await _emailService.EnqueueAsync(
                comercioId,
                gerenteEmail,
                "Alerta: Stock bajo",
                $"El producto '{nombreProducto}' en la sucursal #{sucursalId} tiene stock bajo: {cantidadActual} unidades. Por favor gestione el reabastecimiento.");
        }
    }

    /// <summary>
    /// Crea una notificación por fecha de pago próxima a vencer.
    /// </summary>
    public async Task CrearNotificacionPagoProximoAsync(int comercioId, decimal montoCuota, DateTime fechaCorte)
    {
        var notificacion = new Notificacion
        {
            ComercioId = comercioId,
            SucursalId = null,
            ProductoId = null,
            Titulo = "Pago próximo a vencer",
            Mensaje = $"Su cuota de ${montoCuota:F2} vence el {fechaCorte:dd/MM/yyyy}. Realice el pago para evitar la suspensión del servicio.",
            Leida = false,
            TipoNotificacion = TiposNotificacion.PagoProximo,
            FechaEmision = DateTime.UtcNow
        };

        _dbContext.Notificaciones.Add(notificacion);
        await _dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Crea una notificación por pago vencido (mora).
    /// </summary>
    public async Task CrearNotificacionMoraAsync(int comercioId)
    {
        var notificacion = new Notificacion
        {
            ComercioId = comercioId,
            SucursalId = null,
            ProductoId = null,
            Titulo = "Pago en mora",
            Mensaje = "Su cuenta se encuentra en mora. Realice el pago a la brevedad para evitar la suspensión del servicio.",
            Leida = false,
            TipoNotificacion = TiposNotificacion.Mora,
            FechaEmision = DateTime.UtcNow
        };

        _dbContext.Notificaciones.Add(notificacion);
        await _dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Req 14.2: Devuelve todas las notificaciones no leídas de un comercio.
    /// Solo devuelve los tipos visibles para el rol del usuario (<paramref name="tiposVisibles"/>).
    /// El filtro global de consulta de EF Core sobre ComercioId aporta el aislamiento base entre tenants.
    /// </summary>
    public async Task<List<Notificacion>> GetNotificacionesPendientesAsync(int comercioId, IReadOnlySet<string> tiposVisibles)
    {
        return await _dbContext.Notificaciones
            .IgnoreQueryFilters()
            .Where(n => n.ComercioId == comercioId && !n.Leida && tiposVisibles.Contains(n.TipoNotificacion))
            .OrderByDescending(n => n.FechaEmision)
            .ToListAsync();
    }

    /// <summary>
    /// Req 14.3, 14.4: Marca una notificación como leída, verificando ComercioId para el aislamiento entre tenants.
    /// </summary>
    public async Task MarcarLeidaAsync(int notificacionId, int comercioId, IReadOnlySet<string> tiposVisibles)
    {
        var notificacion = await _dbContext.Notificaciones
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(n => n.Id == notificacionId && n.ComercioId == comercioId
                && tiposVisibles.Contains(n.TipoNotificacion));

        if (notificacion is null)
            throw new InvalidOperationException("Notificación no encontrada o no pertenece al comercio o su tipo no es visible para el rol.");

        notificacion.Leida = true;
        await _dbContext.SaveChangesAsync();
    }
}
