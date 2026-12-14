namespace SaasPOS.Application.DTOs.Results;

/// <summary>Códigos de error del alta del Dueño, usados para el mapeo HTTP.</summary>
public enum AltaDuenoErrorCode
{
    ComercioNoEncontrado,
    DuenoYaExiste,
    EmailDuplicado,
    DatosInvalidos
}

/// <summary>
/// Resultado del alta del Dueño desde el SuperAdmin. Sigue el patrón Ok/Fail de <see cref="ApprovalResult"/>.
/// </summary>
public sealed class AltaDuenoResult
{
    /// <summary>Indica si el alta fue exitosa.</summary>
    public bool Success { get; init; }

    /// <summary>Código de error (nulo cuando hay éxito).</summary>
    public AltaDuenoErrorCode? ErrorCode { get; init; }

    /// <summary>Mensaje descriptivo del fallo (nulo cuando hay éxito).</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Datos del alta (solo en caso de éxito).</summary>
    public CrearDuenoResponse? Value { get; init; }

    /// <summary>Crea un resultado exitoso.</summary>
    public static AltaDuenoResult Ok(CrearDuenoResponse value) => new()
    {
        Success = true,
        Value = value,
    };

    /// <summary>Crea un resultado fallido con el código y el mensaje indicados.</summary>
    public static AltaDuenoResult Fail(AltaDuenoErrorCode code, string message) => new()
    {
        Success = false,
        ErrorCode = code,
        ErrorMessage = message,
    };
}
