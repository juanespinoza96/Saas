namespace SaasPOS.Application.DTOs;

public record ComercioDto(
    int Id,
    string Ruc,
    string RazonSocial,
    int PlanId,
    string PlanNombre,
    string Estado,
    bool UsaFacturacionSRI,
    DateTime FechaRegistro);

public record CreateComercioRequest(
    string Ruc,
    string RazonSocial,
    int PlanId,
    bool UsaFacturacionSRI = false,
    /// <summary>Pago de la licencia inicial a registrar junto con el alta (opcional).</summary>
    LicenciaPagoRequest? Licencia = null);

public record UpdateComercioRequest(
    string RazonSocial,
    int PlanId,
    bool UsaFacturacionSRI);
