using SaasPOS.Application.DTOs.Results;

namespace SaasPOS.Application.Interfaces;

/// <summary>Alta del Dueño de un comercio realizada por el SuperAdmin.</summary>
public interface IAltaDuenoService
{
    /// <summary>
    /// Crea el Dueño del comercio con una contraseña temporal registrada como solicitud de recuperación Aprobada.
    /// </summary>
    Task<AltaDuenoResult> CrearDuenoAsync(int comercioId, string nombre, string email, int superAdminId);
}
