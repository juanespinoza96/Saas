namespace SaasPOS.Application.DTOs;

/// <summary>
/// Datos para registrar el pago de la licencia inicial de un comercio.
/// El monto no viene en el request: lo fija el Precio del plan vigente.
/// </summary>
public record LicenciaPagoRequest(
    string MetodoPago,
    string? Referencia = null);
