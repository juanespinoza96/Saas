using System.Text.RegularExpressions;

namespace SaasPOS.Application.Helpers;

/// <summary>
/// Validación pura de la entrada del alta del Dueño. Solo recorta espacios laterales:
/// no cambia mayúsculas ni minúsculas, para no divergir de la comparación exacta del login.
/// </summary>
public static class AltaDuenoValidator
{
    /// <summary>Longitud máxima del nombre (igual que Usuario.Nombre en AppDbContext).</summary>
    public const int NombreMaxLength = 200;

    /// <summary>Longitud máxima del correo (igual que Usuario.Email en AppDbContext).</summary>
    public const int EmailMaxLength = 256;

    private static readonly Regex EmailRegex = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);

    /// <summary>
    /// Recorta espacios laterales y valida; devuelve los valores normalizados o el primer error en español.
    /// </summary>
    public static (bool IsValid, string Nombre, string Email, string? Error) Validate(string? nombre, string? email)
    {
        var n = nombre?.Trim() ?? string.Empty;
        var e = email?.Trim() ?? string.Empty;

        if (n.Length == 0)
            return (false, n, e, "El nombre es obligatorio.");
        if (n.Length > NombreMaxLength)
            return (false, n, e, $"El nombre no puede superar {NombreMaxLength} caracteres.");
        if (e.Length == 0)
            return (false, n, e, "El correo es obligatorio.");
        if (e.Length > EmailMaxLength)
            return (false, n, e, $"El correo no puede superar {EmailMaxLength} caracteres.");
        if (!EmailRegex.IsMatch(e))
            return (false, n, e, "El correo no tiene un formato válido.");

        return (true, n, e, null);
    }
}
