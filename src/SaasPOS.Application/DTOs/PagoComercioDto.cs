using SaasPOS.Domain;

namespace SaasPOS.Application.DTOs;

public record PagoComercioDto(
    int Id,
    int ComercioId,
    int SuscripcionId,
    decimal MontoPagado,
    DateOnly FechaPago,
    string MetodoPago,
    string? Referencia,
    int RegistradoPor,
    /// <summary>Tipo del pago: Mensualidad o Licencia (por defecto, Mensualidad).</summary>
    string Tipo = TiposPago.Mensualidad);
