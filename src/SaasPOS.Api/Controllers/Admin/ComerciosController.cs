using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;

namespace SaasPOS.Api.Controllers.Admin;

[ApiController]
[Route("api/admin/comercios")]
[Authorize(Policy = "SuperAdminOnly")]
public class ComerciosController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IJtiBlocklist _jtiBlocklist;
    private readonly IAuditService _auditService;
    private readonly IBillingService _billingService;

    public ComerciosController(AppDbContext db, IJtiBlocklist jtiBlocklist, IAuditService auditService, IBillingService billingService)
    {
        _db = db;
        _jtiBlocklist = jtiBlocklist;
        _auditService = auditService;
        _billingService = billingService;
    }

    /// <summary>
    /// GET /api/admin/comercios — Lista todos los comercios con la información del plan
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var comercios = await _db.Comercios
            .IgnoreQueryFilters()
            .Include(c => c.Plan)
            .Include(c => c.Suscripciones)
            .Select(c => new
            {
                c.Id,
                c.Ruc,
                c.RazonSocial,
                c.PlanId,
                PlanNombre = c.Plan.Nombre,
                c.Estado,
                c.UsaFacturacionSRI,
                c.FechaRegistro,
                FechaProximoCorte = c.Suscripciones
                    .OrderByDescending(s => s.FechaInicio)
                    .Select(s => (DateOnly?)s.FechaProximoCorte)
                    .FirstOrDefault()
            })
            .ToListAsync();

        return Ok(comercios);
    }

    /// <summary>
    /// POST /api/admin/comercios — Crea un nuevo comercio (Req 2.1, 2.2, 17.1)
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateComercioRequest request)
    {
        // Valida el método de pago de la licencia antes de abrir la transacción,
        // para que un valor inválido no deje nada persistido. Se guarda el valor canónico.
        if (request.Licencia is not null)
        {
            var errorMetodo = ValidarMetodoPago(request.Licencia.MetodoPago, out var metodoCanonico);
            if (errorMetodo is not null)
                return errorMetodo;

            request = request with { Licencia = request.Licencia with { MetodoPago = metodoCanonico } };
        }

        // Valida la unicidad del RUC (Req 2.2)
        var rucExists = await _db.Comercios
            .IgnoreQueryFilters()
            .AnyAsync(c => c.Ruc == request.Ruc);

        if (rucExists)
            return Conflict(new { error = "El RUC ya está registrado.", code = "RUC_DUPLICATE" });

        // Valida que el plan exista
        var plan = await _db.Planes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => p.Id == request.PlanId);

        if (plan is null)
            return NotFound(new { error = "Plan no encontrado.", code = "PLAN_NOT_FOUND" });

        var comercio = new Comercio
        {
            Ruc = request.Ruc,
            RazonSocial = request.RazonSocial,
            PlanId = request.PlanId,
            UsaFacturacionSRI = request.UsaFacturacionSRI,
            Estado = "Activo",
            FechaRegistro = DateTime.UtcNow
        };

        var usuarioId = GetUsuarioId();

        // Alta atómica: comercio, configuración, suscripción y licencia (si viene)
        // se confirman juntos. Si algo falla, el rollback no deja nada persistido.
        await using var transaction = await _db.Database.BeginTransactionAsync();

        try
        {
            _db.Comercios.Add(comercio);
            await _db.SaveChangesAsync();

            // Configuración por defecto del comercio (Req 17.1)
            var configuracion = new ConfiguracionComercio
            {
                ComercioId = comercio.Id,
                EsBarEscolar = false,
                MostrarBotonCliente = true,
                PermiteVentaEnNegativo = false,
                ImpresionAutomaticaTicket = false
            };

            _db.ConfiguracionesComercio.Add(configuracion);
            await _db.SaveChangesAsync();

            // Suscripción inicial: cuota proporcional y corte el día 3 (ciclo de cobro)
            await _billingService.ContratarPlanAsync(comercio.Id, comercio.PlanId, DateTime.UtcNow);

            // Licencia inicial opcional (el servicio no abre transacción propia)
            if (request.Licencia is not null)
            {
                await _billingService.RegistrarLicenciaAsync(
                    comercio.Id,
                    request.Licencia.MetodoPago,
                    request.Licencia.Referencia,
                    // Siempre hay un SuperAdmin autenticado (política SuperAdminOnly)
                    usuarioId ?? 0);
            }

            // Req 15.1: registro de auditoría de la creación del comercio
            await _auditService.RegistrarAsync(
                comercio.Id,
                usuarioId,
                "Crear",
                "Comercios",
                comercio.Id.ToString(),
                null,
                new { comercio.Id, comercio.Ruc, comercio.RazonSocial, comercio.PlanId, comercio.UsaFacturacionSRI, comercio.Estado });

            await transaction.CommitAsync();
        }
        catch
        {
            // Revierte todo lo escrito; la excepción la gestiona el middleware global
            await transaction.RollbackAsync();
            throw;
        }

        var dto = new ComercioDto(
            comercio.Id,
            comercio.Ruc,
            comercio.RazonSocial,
            comercio.PlanId,
            plan.Nombre,
            comercio.Estado,
            comercio.UsaFacturacionSRI,
            comercio.FechaRegistro);

        return CreatedAtAction(nameof(GetById), new { id = comercio.Id }, dto);
    }

    /// <summary>
    /// GET /api/admin/comercios/{id} — Obtiene el detalle de un comercio
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        var comercio = await _db.Comercios
            .IgnoreQueryFilters()
            .Include(c => c.Plan)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (comercio is null)
            return NotFound(new { error = "Comercio no encontrado.", code = "COMERCIO_NOT_FOUND" });

        var dto = new ComercioDto(
            comercio.Id,
            comercio.Ruc,
            comercio.RazonSocial,
            comercio.PlanId,
            comercio.Plan.Nombre,
            comercio.Estado,
            comercio.UsaFacturacionSRI,
            comercio.FechaRegistro);

        return Ok(dto);
    }

    /// <summary>
    /// PUT /api/admin/comercios/{id} — Actualiza el comercio (RazonSocial, PlanId, UsaFacturacionSRI)
    /// Req 1.6: Si PlanId cambia, desactiva usuarios con roles no permitidos por el nuevo plan.
    /// </summary>
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateComercioRequest request)
    {
        var comercio = await _db.Comercios
            .IgnoreQueryFilters()
            .Include(c => c.Plan)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (comercio is null)
            return NotFound(new { error = "Comercio no encontrado.", code = "COMERCIO_NOT_FOUND" });

        // Valida que el plan exista
        var plan = await _db.Planes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => p.Id == request.PlanId);

        if (plan is null)
            return NotFound(new { error = "Plan no encontrado.", code = "PLAN_NOT_FOUND" });

        // Captura los valores previos para la auditoría
        var valoresAnteriores = new { comercio.Id, comercio.RazonSocial, PlanId = comercio.PlanId, comercio.UsaFacturacionSRI };

        var planCambio = comercio.PlanId != request.PlanId;

        comercio.RazonSocial = request.RazonSocial;
        comercio.UsaFacturacionSRI = request.UsaFacturacionSRI;

        await _db.SaveChangesAsync();

        // Req 1.6: Si el plan cambió, se usa el mismo camino que CambiarPlan (sincroniza
        // comercio y suscripción, sin cobro) y se desactivan los usuarios con roles no permitidos
        if (planCambio)
        {
            await _billingService.CambiarPlanAsync(id, request.PlanId);
            await DesactivarUsuariosConRolesInvalidosAsync(id, plan.Nombre);
        }

        // Req 15.1: registro de auditoría de la actualización del comercio
        var usuarioId = GetUsuarioId();
        await _auditService.RegistrarAsync(
            comercio.Id,
            usuarioId,
            "Actualizar",
            "Comercios",
            comercio.Id.ToString(),
            valoresAnteriores,
            new { comercio.Id, comercio.RazonSocial, comercio.PlanId, comercio.UsaFacturacionSRI });

        var dto = new ComercioDto(
            comercio.Id,
            comercio.Ruc,
            comercio.RazonSocial,
            comercio.PlanId,
            plan.Nombre,
            comercio.Estado,
            comercio.UsaFacturacionSRI,
            comercio.FechaRegistro);

        return Ok(dto);
    }

    /// <summary>
    /// PATCH /api/admin/comercios/{id}/suspender — Suspende el comercio (Req 2.3)
    /// Establece Activo=false e invalida todas las sesiones activas mediante la blocklist.
    /// </summary>
    [HttpPatch("{id:int}/suspender")]
    public async Task<IActionResult> Suspender(int id)
    {
        var comercio = await _db.Comercios
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == id);

        if (comercio is null)
            return NotFound(new { error = "Comercio no encontrado.", code = "COMERCIO_NOT_FOUND" });

        comercio.Estado = "Suspendido";
        // Suspensión decidida por el SuperAdmin: un pago de mensualidad no la revierte
        comercio.MotivoSuspension = MotivosSuspension.Administrativa;
        await _db.SaveChangesAsync();

        // Invalida todas las sesiones activas de este comercio (Req 2.3)
        _jtiBlocklist.BlockAllForComercio(id);

        // Req 15.1: registro de auditoría de la suspensión del comercio
        var usuarioId = GetUsuarioId();
        await _auditService.RegistrarAsync(
            id,
            usuarioId,
            "Suspender",
            "Comercios",
            id.ToString(),
            new { Estado = "Activo" },
            new { Estado = "Suspendido" });

        return Ok(new { message = "Comercio suspendido exitosamente." });
    }

    /// <summary>
    /// PATCH /api/admin/comercios/{id}/reactivar — Reactiva el comercio (Req 2.4)
    /// Establece Activo=true. Los usuarios activos previamente recuperan el acceso automáticamente
    /// porque la marca de tiempo de la blocklist es anterior a la de los tokens nuevos.
    /// </summary>
    [HttpPatch("{id:int}/reactivar")]
    public async Task<IActionResult> Reactivar(int id)
    {
        var comercio = await _db.Comercios
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == id);

        if (comercio is null)
            return NotFound(new { error = "Comercio no encontrado.", code = "COMERCIO_NOT_FOUND" });

        comercio.Estado = "Activo";
        // Al reactivar ya no hay motivo de suspensión
        comercio.MotivoSuspension = null;
        await _db.SaveChangesAsync();

        // Req 15.1: registro de auditoría de la reactivación del comercio
        var usuarioId = GetUsuarioId();
        await _auditService.RegistrarAsync(
            id,
            usuarioId,
            "Reactivar",
            "Comercios",
            id.ToString(),
            new { Estado = "Suspendido" },
            new { Estado = "Activo" });

        return Ok(new { message = "Comercio reactivado exitosamente." });
    }

    /// <summary>
    /// PATCH /api/admin/comercios/{id}/plan — Cambia el plan (Req 2.5, Req 1.6)
    /// Actualiza el PlanId del Comercio; SubscriptionMiddleware aplica los nuevos límites de inmediato.
    /// Si el nuevo plan no permite ciertos roles, los usuarios con esos roles quedan inactivos.
    /// </summary>
    [HttpPatch("{id:int}/plan")]
    public async Task<IActionResult> CambiarPlan(int id, [FromBody] CambiarPlanRequest request)
    {
        var comercio = await _db.Comercios
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == id);

        if (comercio is null)
            return NotFound(new { error = "Comercio no encontrado.", code = "COMERCIO_NOT_FOUND" });

        var plan = await _db.Planes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => p.Id == request.PlanId);

        if (plan is null)
            return NotFound(new { error = "Plan no encontrado.", code = "PLAN_NOT_FOUND" });

        // Mismo camino que Update: sincroniza comercio y suscripción, sin cobro.
        // Si el plan es el mismo no hace nada.
        await _billingService.CambiarPlanAsync(id, request.PlanId);

        // Req 1.6: Desactivar usuarios con roles no permitidos por el nuevo plan
        var usuariosDesactivados = await DesactivarUsuariosConRolesInvalidosAsync(id, plan.Nombre);

        return Ok(new { message = "Plan actualizado exitosamente.", planId = plan.Id, planNombre = plan.Nombre, usuariosDesactivados });
    }

    /// <summary>
    /// GET /api/admin/comercios/{id}/usuarios — Usuarios del comercio (sin hash de contraseña)
    /// </summary>
    [HttpGet("{id:int}/usuarios")]
    public async Task<IActionResult> GetUsuarios(int id)
    {
        var existe = await _db.Comercios
            .IgnoreQueryFilters()
            .AnyAsync(c => c.Id == id);

        if (!existe)
            return NotFound(new { error = "Comercio no encontrado.", code = "COMERCIO_NOT_FOUND" });

        var usuarios = await _db.Usuarios
            .IgnoreQueryFilters()
            .Where(u => u.ComercioId == id)
            .OrderBy(u => u.Nombre)
            .Select(u => new UsuarioComercioDto(u.Id, u.Nombre, u.Email, u.Rol, u.Activo))
            .ToListAsync();

        return Ok(usuarios);
    }

    /// <summary>
    /// GET /api/admin/comercios/{id}/pagos — Historial de pagos
    /// </summary>
    [HttpGet("{id:int}/pagos")]
    public async Task<IActionResult> GetPagos(int id)
    {
        var pagos = await _db.PagosComercio
            .IgnoreQueryFilters()
            .Where(p => p.ComercioId == id)
            .OrderByDescending(p => p.FechaPago)
            .Select(p => new PagoComercioDto(
                p.Id,
                p.ComercioId,
                p.SuscripcionId,
                p.MontoPagado,
                p.FechaPago,
                p.MetodoPago,
                p.Referencia,
                p.RegistradoPor,
                p.Tipo))
            .ToListAsync();

        return Ok(pagos);
    }

    /// <summary>
    /// POST /api/admin/comercios/{id}/pagos — Registrar pago manual (Req 19.8, 20.6)
    /// </summary>
    [HttpPost("{id:int}/pagos")]
    public async Task<IActionResult> RegistrarPago(int id, [FromBody] PagoDto request)
    {
        if (request is null)
            return BadRequest(new { error = "El método de pago es obligatorio.", code = "METODO_PAGO_REQUERIDO" });

        // Valida el método de pago y guarda siempre el valor canónico
        var errorMetodo = ValidarMetodoPago(request.MetodoPago, out var metodoCanonico);
        if (errorMetodo is not null)
            return errorMetodo;

        request = request with { MetodoPago = metodoCanonico };

        bool success;
        try
        {
            success = await _billingService.RegistrarPagoAsync(id, request);
        }
        catch (InvalidOperationException ex) when (ex.Message == "TRIAL_REQUIERE_CONVERSION")
        {
            // Un trial no admite pago de mensualidad: primero debe convertirse
            return Conflict(new
            {
                error = "El comercio está en período de prueba. Primero debe convertirse el trial a una suscripción paga antes de registrar una mensualidad.",
                code = "TRIAL_REQUIERE_CONVERSION"
            });
        }

        if (!success)
            return NotFound(new { error = "No se encontró suscripción activa para el comercio.", code = "SUSCRIPCION_NOT_FOUND" });

        return Ok(new { message = "Pago registrado exitosamente." });
    }

    /// <summary>
    /// POST /api/admin/comercios/{id}/licencia — Registra el pago de la licencia inicial.
    /// El monto es el Precio del plan vigente. No exige un estado de suscripción concreto
    /// y nunca se registra al reactivar. Responde 409 si la licencia ya fue pagada.
    /// </summary>
    [HttpPost("{id:int}/licencia")]
    public async Task<IActionResult> RegistrarLicencia(int id, [FromBody] LicenciaPagoRequest request)
    {
        if (request is null)
            return BadRequest(new { error = "El método de pago es obligatorio.", code = "METODO_PAGO_REQUERIDO" });

        var errorMetodo = ValidarMetodoPago(request.MetodoPago, out var metodoCanonico);
        if (errorMetodo is not null)
            return errorMetodo;

        var existe = await _db.Comercios
            .IgnoreQueryFilters()
            .AnyAsync(c => c.Id == id);

        if (!existe)
            return NotFound(new { error = "Comercio no encontrado.", code = "COMERCIO_NOT_FOUND" });

        PagoComercio pago;
        try
        {
            pago = await _billingService.RegistrarLicenciaAsync(
                id,
                metodoCanonico,
                request.Referencia,
                // Siempre hay un SuperAdmin autenticado (política SuperAdminOnly)
                GetUsuarioId() ?? 0);
        }
        catch (InvalidOperationException ex) when (ex.Message == "LICENCIA_YA_PAGADA")
        {
            return LicenciaYaPagada();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // Peticiones simultáneas: el índice único parcial en la BD rechaza la segunda
            return LicenciaYaPagada();
        }

        return Ok(new PagoComercioDto(
            pago.Id,
            pago.ComercioId,
            pago.SuscripcionId,
            pago.MontoPagado,
            pago.FechaPago,
            pago.MetodoPago,
            pago.Referencia,
            pago.RegistradoPor,
            pago.Tipo));
    }

    /// <summary>
    /// GET /api/admin/comercios/{id}/cobro — Resumen de cobro: plan vigente, licencia,
    /// motivo de suspensión, cuota y próximo corte.
    /// </summary>
    [HttpGet("{id:int}/cobro")]
    public async Task<IActionResult> GetCobro(int id)
    {
        var resumen = await _billingService.ObtenerResumenCobroAsync(id);

        if (resumen is null)
            return NotFound(new { error = "Comercio no encontrado.", code = "COMERCIO_NOT_FOUND" });

        return Ok(resumen);
    }

    /// <summary>
    /// Valida el método de pago contra la lista cerrada. Devuelve null si es válido
    /// (con el valor canónico en <paramref name="canonico"/>) o la respuesta 400 correspondiente.
    /// </summary>
    private IActionResult? ValidarMetodoPago(string? metodoPago, out string canonico)
    {
        if (string.IsNullOrWhiteSpace(metodoPago))
        {
            canonico = string.Empty;
            return BadRequest(new { error = "El método de pago es obligatorio.", code = "METODO_PAGO_REQUERIDO" });
        }

        if (!MetodosPago.TryNormalizar(metodoPago, out canonico))
        {
            return BadRequest(new
            {
                error = $"Método de pago inválido. Valores admitidos: {string.Join(", ", MetodosPago.Todos)}.",
                code = "METODO_PAGO_INVALIDO"
            });
        }

        return null;
    }

    private IActionResult LicenciaYaPagada() =>
        Conflict(new
        {
            error = "La licencia de este comercio ya fue pagada.",
            code = "LICENCIA_YA_PAGADA"
        });

    /// <summary>
    /// Req 1.6: Desactiva usuarios activos cuyo rol no está permitido por el nuevo plan.
    /// El rol Dueño está permitido en todos los planes, por lo que nunca se desactiva.
    /// </summary>
    /// <param name="comercioId">ID del comercio cuyo plan cambió.</param>
    /// <param name="nombrePlan">Nombre del nuevo plan asignado al comercio.</param>
    /// <returns>Cantidad de usuarios desactivados.</returns>
    private async Task<int> DesactivarUsuariosConRolesInvalidosAsync(int comercioId, string nombrePlan)
    {
        var rolesPermitidos = RolePlanMapping.GetRolesParaPlan(nombrePlan);

        // Obtener usuarios activos del comercio cuyo rol NO está en los roles permitidos del nuevo plan
        var usuariosInvalidos = await _db.Usuarios
            .IgnoreQueryFilters()
            .Where(u => u.ComercioId == comercioId && u.Activo)
            .ToListAsync();

        var desactivados = 0;
        foreach (var usuario in usuariosInvalidos)
        {
            if (!rolesPermitidos.Contains(usuario.Rol))
            {
                usuario.Activo = false;
                desactivados++;
            }
        }

        if (desactivados > 0)
        {
            await _db.SaveChangesAsync();
        }

        return desactivados;
    }

    private int? GetUsuarioId()
    {
        var sub = User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        return sub is not null ? int.Parse(sub) : null;
    }
}

/// <summary>
/// Cuerpo de la petición para el endpoint PATCH /api/admin/comercios/{id}/plan endpoint
/// </summary>
public record CambiarPlanRequest(int PlanId);
