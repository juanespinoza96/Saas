namespace SaasPOS.Application.Helpers;

/// <summary>
/// Filtro de notificaciones por rol (función pura, sin acceso a base de datos).
/// Política deny-by-default: un tipo que no figure en la tabla no es visible para ningún rol.
/// </summary>
public static class FiltroNotificaciones
{
    private static readonly IReadOnlySet<string> Vacio = new HashSet<string>();

    /// <summary>Tipos de facturación y trial: solo Dueño y Gerente.</summary>
    private static readonly IReadOnlySet<string> TiposDuenoGerente = new HashSet<string>
    {
        TiposNotificacion.PagoProximo,
        TiposNotificacion.Mora,
        TiposNotificacion.TrialPorExpirar,
        TiposNotificacion.TrialUrgente,
        TiposNotificacion.TrialExpirado,
        TiposNotificacion.StockBajo
    };

    /// <summary>Dueño, Gerente y Bodeguero ven el stock bajo.</summary>
    private static readonly IReadOnlySet<string> TiposBodeguero = new HashSet<string>
    {
        TiposNotificacion.StockBajo
    };

    /// <summary>
    /// Devuelve los tipos de notificación visibles para un rol.
    /// Supervisor, Cajero, roles desconocidos y valores nulos reciben un conjunto vacío.
    /// </summary>
    public static IReadOnlySet<string> TiposVisiblesPara(string? rol) => rol switch
    {
        "Dueño" or "Gerente" => TiposDuenoGerente,
        "Bodeguero" => TiposBodeguero,
        _ => Vacio
    };
}
