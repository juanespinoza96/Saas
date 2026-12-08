namespace SaasPOS.Application.DTOs;

/// <summary>
/// Plan de suscripción. Precio es la licencia (pago único); CuotaMensual es la mensualidad.
/// </summary>
public record PlanDto(int Id, string Nombre, decimal Precio, int LimiteUsuarios, int LimiteAtributos, decimal CuotaMensual);

/// <summary>
/// Request de actualización de plan. CuotaMensual es opcional: si no viene, no cambia.
/// </summary>
public record UpdatePlanRequest(
    decimal Precio,
    int LimiteUsuarios,
    int LimiteAtributos,
    decimal? CuotaMensual = null);
