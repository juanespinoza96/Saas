using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.DTOs.Results;
using SaasPOS.Application.Interfaces;

namespace SaasPOS.Api.Controllers.Admin;

/// <summary>
/// Alta del Dueño de un comercio desde el panel SuperAdmin.
/// </summary>
[ApiController]
[Route("api/admin/comercios/{comercioId:int}/dueno")]
[Authorize(Policy = "SuperAdminOnly")]
public class ComercioDuenoController : ControllerBase
{
    private readonly IAltaDuenoService _altaDuenoService;

    public ComercioDuenoController(IAltaDuenoService altaDuenoService)
    {
        _altaDuenoService = altaDuenoService;
    }

    /// <summary>
    /// POST /api/admin/comercios/{comercioId}/dueno — Crea el Dueño del comercio con contraseña temporal.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> CrearDueno(int comercioId, [FromBody] CrearDuenoRequest request)
    {
        // El id del SuperAdmin viene del claim sub o NameIdentifier; si falta o no es válido, 401.
        var claim = User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(claim, out var superAdminId))
        {
            return Unauthorized(new { error = "No se pudo identificar al usuario autenticado.", code = "UNAUTHORIZED" });
        }

        var resultado = await _altaDuenoService.CrearDuenoAsync(
            comercioId, request?.Nombre ?? string.Empty, request?.Email ?? string.Empty, superAdminId);

        if (resultado.Success)
        {
            // La respuesta incluye la contraseña temporal: no debe almacenarse en caché.
            Response.Headers["Cache-Control"] = "no-store";
            return StatusCode(StatusCodes.Status201Created, resultado.Value);
        }

        var mensaje = resultado.ErrorMessage ?? "No se pudo crear el Dueño.";
        return resultado.ErrorCode switch
        {
            AltaDuenoErrorCode.DatosInvalidos =>
                BadRequest(new { error = mensaje, code = "DATOS_INVALIDOS" }),
            AltaDuenoErrorCode.ComercioNoEncontrado =>
                NotFound(new { error = mensaje, code = "COMERCIO_NOT_FOUND" }),
            AltaDuenoErrorCode.DuenoYaExiste =>
                Conflict(new { error = mensaje, code = "OWNER_ALREADY_EXISTS" }),
            AltaDuenoErrorCode.EmailDuplicado =>
                Conflict(new { error = mensaje, code = "EMAIL_ALREADY_EXISTS" }),
            _ => StatusCode(StatusCodes.Status500InternalServerError,
                new { error = "Error interno al crear el Dueño.", code = "INTERNAL_ERROR" })
        };
    }
}
