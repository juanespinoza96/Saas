namespace SaasPOS.Application.DTOs;

/// <summary>
/// Respuesta del alta del Dueño. Incluye la contraseña temporal en texto plano,
/// que solo se entrega en esta respuesta, y su fecha de expiración.
/// </summary>
public record CrearDuenoResponse(
    UsuarioComercioDto Usuario,
    int SolicitudId,
    string TempPassword,
    DateTime FechaExpiracion);
