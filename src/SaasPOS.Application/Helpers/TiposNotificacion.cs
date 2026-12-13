namespace SaasPOS.Application.Helpers;

/// <summary>
/// Tipos de notificación que emiten NotificationService y BillingService (fuente única).
/// Los emisores, el filtro por rol y la prueba de cobertura comparten estas constantes:
/// todo tipo nuevo debe declararse aquí y recibir audiencia en <see cref="FiltroNotificaciones"/>.
/// </summary>
public static class TiposNotificacion
{
    /// <summary>Emitido por NotificationService cuando el stock cae bajo el mínimo.</summary>
    public const string StockBajo = "StockBajo";

    /// <summary>Emitido por NotificationService cuando la cuota está próxima a vencer.</summary>
    public const string PagoProximo = "PagoProximo";

    /// <summary>Emitido por NotificationService cuando la cuenta entra en mora.</summary>
    public const string Mora = "Mora";

    /// <summary>Emitido por BillingService a 5 días del fin del trial.</summary>
    public const string TrialPorExpirar = "Trial por Expirar";

    /// <summary>Emitido por BillingService a 2 días del fin del trial.</summary>
    public const string TrialUrgente = "Trial Urgente";

    /// <summary>Emitido por BillingService el día en que expira el trial.</summary>
    public const string TrialExpirado = "Trial Expirado";
}
