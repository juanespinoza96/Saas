namespace SaasPOS.Application.DTOs;

/// <summary>
/// Resumen del estado de cobro de un comercio: plan vigente, licencia, suspensión y cuota.
/// </summary>
public record ResumenCobroDto(
    int ComercioId,
    int PlanId,
    string PlanNombre,
    /// <summary>Licencia del plan vigente (pago único).</summary>
    decimal LicenciaPrecio,
    /// <summary>Mensualidad del plan vigente.</summary>
    decimal CuotaMensual,
    /// <summary>True si consta un pago de tipo Licencia.</summary>
    bool LicenciaPagada,
    /// <summary>Monto de la licencia pagada; si está pendiente, el monto pendiente (Plan.Precio).</summary>
    decimal LicenciaMonto,
    /// <summary>Fecha del pago de la licencia; nulo si está pendiente.</summary>
    DateOnly? LicenciaFechaPago,
    /// <summary>Mora | Administrativa | TrialExpirado; nulo si el comercio no está suspendido por un motivo.</summary>
    string? MotivoSuspension,
    string ComercioEstado,
    /// <summary>Estado de la suscripción más reciente; nulo si no tiene suscripción.</summary>
    string? CuotaEstado,
    decimal? CuotaMonto,
    bool? CuotaEsProporcional,
    DateOnly? ProximoCorte);
