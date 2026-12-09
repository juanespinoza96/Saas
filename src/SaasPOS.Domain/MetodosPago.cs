namespace SaasPOS.Domain;

/// <summary>
/// Métodos de pago admitidos en <c>PagoComercio.Metodo</c> (lista cerrada).
/// </summary>
public static class MetodosPago
{
    /// <summary>Pago por transferencia bancaria.</summary>
    public const string Transferencia = "Transferencia";

    /// <summary>Pago en efectivo.</summary>
    public const string Efectivo = "Efectivo";

    /// <summary>Pago con tarjeta.</summary>
    public const string Tarjeta = "Tarjeta";

    /// <summary>Pago con cheque.</summary>
    public const string Cheque = "Cheque";

    /// <summary>Todos los métodos de pago válidos, en su forma canónica.</summary>
    public static readonly IReadOnlyList<string> Todos = new[]
    {
        Transferencia,
        Efectivo,
        Tarjeta,
        Cheque
    };

    /// <summary>
    /// Normaliza un método de pago comparando sin distinguir mayúsculas e ignorando
    /// espacios al inicio y al final. Devuelve el valor canónico en <paramref name="normalizado"/>.
    /// </summary>
    /// <returns>
    /// <c>true</c> si el valor es válido; <c>false</c> (con <see cref="string.Empty"/>)
    /// si es nulo, vacío o no pertenece a la lista.
    /// </returns>
    public static bool TryNormalizar(string? valor, out string normalizado)
    {
        normalizado = string.Empty;

        if (string.IsNullOrWhiteSpace(valor))
            return false;

        var recortado = valor.Trim();
        foreach (var metodo in Todos)
        {
            if (string.Equals(metodo, recortado, StringComparison.OrdinalIgnoreCase))
            {
                normalizado = metodo;
                return true;
            }
        }

        return false;
    }
}
