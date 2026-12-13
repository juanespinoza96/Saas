namespace SaasPOS.Tests;

/// <summary>
/// Una entrada de la lista blanca: endpoint (verbo + plantilla de ruta) con su justificación.
/// </summary>
/// <param name="Verbo">Verbo HTTP en mayúsculas (GET, POST, ...).</param>
/// <param name="Ruta">Plantilla de ruta tal como la declara el controlador, con barra inicial.</param>
/// <param name="Justificacion">Por qué el endpoint se mantiene así (obligatoria, no vacía).</param>
public sealed record EntradaListaBlanca(string Verbo, string Ruta, string Justificacion);

/// <summary>
/// Listas revisadas que usa la prueba de contrato <c>EndpointsDeclaranPoliticaTests</c>
/// (Property 8, deny-by-default). Añadir un endpoint nuevo con solo <c>TenantAccess</c>,
/// con <c>[AllowAnonymous]</c> o con <c>[Authorize]</c> sin política obliga a editar este
/// archivo, de modo que la excepción pase por revisión de código con su justificación.
/// Requisitos 10.4 y 6.8.
/// </summary>
public static class ListaBlancaTenantAccess
{
    /// <summary>
    /// Endpoints que se mantienen solo con la política <c>TenantAccess</c> (cualquier rol del tenant).
    /// </summary>
    public static readonly IReadOnlyList<EntradaListaBlanca> TenantAccess = new List<EntradaListaBlanca>
    {
        // ── Lecturas de baja sensibilidad usadas por todos los roles (Requisito 6.8) ──
        new("GET", "/api/tenants/sucursales",
            "Lista de sucursales del comercio: dato de configuración no sensible que todos los roles necesitan (selector de sucursal)."),
        new("GET", "/api/tenants/categorias",
            "Categorías del comercio: dato de configuración no sensible usado por varios roles (POS, inventario)."),
        new("GET", "/api/tenants/categorias/{id:int}/atributos",
            "Atributos dinámicos de la categoría: dato de configuración no sensible necesario para mostrar productos en varios roles."),
        new("GET", "/api/tenants/stock/sucursal/{sucursalId:int}",
            "Stock por sucursal: lo consultan Cajero (disponibilidad), Bodeguero, Supervisor, Gerente y Dueño."),
        new("GET", "/api/tenants/ventas/{id:int}/estado-sri",
            "Estado SRI de una venta del comercio: solo lectura, sin datos sensibles, consultado desde varios roles."),
        new("GET", "/api/tenants/timezones",
            "Catálogo de zonas horarias: no es sensible, solo exige autenticación con cualquier rol del tenant."),
    };

    /// <summary>
    /// Endpoints con <c>[AllowAnonymous]</c> explícito (excepciones documentadas).
    /// </summary>
    public static readonly IReadOnlyList<EntradaListaBlanca> AllowAnonymous = new List<EntradaListaBlanca>
    {
        new("POST", "/api/tenants/auth/login",
            "Inicio de sesión: por definición se invoca sin token."),
        new("POST", "/api/tenants/auth/password-recovery/request",
            "Solicitud de recuperación de contraseña: la hace un usuario que no puede iniciar sesión."),
    };
}
