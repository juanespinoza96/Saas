namespace SaasPOS.Api.Security;

/// <summary>
/// Nombres de políticas de autorización (fuente única).
/// Program.cs, los controladores y las pruebas comparten estas constantes.
/// </summary>
public static class Policies
{
    // ── Políticas existentes ──────────────────────────────────────────────────
    public const string TenantAccess = "TenantAccess";
    public const string CanManageUsers = "CanManageUsers";
    public const string CanManageProducts = "CanManageProducts";
    public const string CanSell = "CanSell";
    public const string CanViewReports = "CanViewReports";
    public const string CanManageStock = "CanManageStock";
    public const string CanManageConfig = "CanManageConfig";
    public const string CanManageSucursales = "CanManageSucursales";
    public const string SuperAdminOnly = "SuperAdminOnly";

    // ── Políticas nuevas ──────────────────────────────────────────────────────
    /// <summary>Dueño, Gerente.</summary>
    public const string CanUseAI = "CanUseAI";
    /// <summary>Dueño, Gerente.</summary>
    public const string CanViewCatalogCosts = "CanViewCatalogCosts";
    /// <summary>Dueño, Gerente, Bodeguero.</summary>
    public const string CanViewRecipes = "CanViewRecipes";
    /// <summary>Dueño, Gerente, Cajero.</summary>
    public const string CanViewClientes = "CanViewClientes";
    /// <summary>Dueño, Gerente, Supervisor, Cajero.</summary>
    public const string CanViewVentas = "CanViewVentas";
    /// <summary>Dueño, Gerente, Cajero, Bodeguero.</summary>
    public const string CanViewCatalog = "CanViewCatalog";
    /// <summary>Dueño, Gerente, Cajero (el Bodeguero no ve precios).</summary>
    public const string CanViewPreciosVolumen = "CanViewPreciosVolumen";
    /// <summary>Todos los roles del tenant; el contenido se filtra por rol y tipo (FiltroNotificaciones).</summary>
    public const string CanViewNotificaciones = "CanViewNotificaciones";
    /// <summary>Dueño, Gerente: aprobar, rechazar y consultar solicitudes de recuperación de contraseña.</summary>
    public const string CanManagePasswordRecovery = "CanManagePasswordRecovery";
    /// <summary>Solo Dueño: estado del servicio de IA.</summary>
    public const string CanViewAIHealth = "CanViewAIHealth";
    /// <summary>Todos los roles del tenant: lectura de la configuración de la sucursal (el POS la necesita para operar).</summary>
    public const string CanViewConfiguracion = "CanViewConfiguracion";
    /// <summary>Solo Dueño: zona horaria por defecto del comercio.</summary>
    public const string CanUpdateZonaHorariaDefecto = "CanUpdateZonaHorariaDefecto";
    /// <summary>
    /// Cualquier usuario autenticado, sin exigir rol ni plan. Equivale al [Authorize] sin política
    /// que usaban change-password, change-password-voluntary, refresh y logout.
    /// </summary>
    public const string Authenticated = "Authenticated";
}
