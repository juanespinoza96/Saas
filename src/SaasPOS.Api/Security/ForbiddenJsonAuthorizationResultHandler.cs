using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace SaasPOS.Api.Security;

/// <summary>
/// Cuando una política de autorización deniega a un usuario autenticado, responde
/// 403 con cuerpo JSON y código estable FORBIDDEN (en lugar de un 403 vacío).
/// El resto de resultados (éxito, 401) se delega en el manejador por defecto.
/// </summary>
public sealed class ForbiddenJsonAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden && !context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "Acceso denegado. Su rol no tiene permiso para este recurso.",
                code = "FORBIDDEN"
            });
            return;
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
