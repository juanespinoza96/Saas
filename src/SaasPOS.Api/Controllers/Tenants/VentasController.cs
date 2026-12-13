using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaasPOS.Api.Extensions;
using SaasPOS.Api.Security;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.Helpers;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;

namespace SaasPOS.Api.Controllers.Tenants;

[ApiController]
[Route("api/tenants/ventas")]
public class VentasController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IStockService _stockService;
    private readonly IAuditService _auditService;
    private readonly IComprobantesConfigService _comprobantesConfigService;
    // IServiceScopeFactory en lugar de ISecurityAuditService: la auditoría de violación de
    // acceso es fire-and-forget y sobrevive al request, por lo que crea su propio scope en vez
    // de reutilizar el AppDbContext Scoped del request (evita ObjectDisposedException).
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ITimezoneService _timezoneService;

    public VentasController(
        AppDbContext db,
        ITenantContext tenantContext,
        IStockService stockService,
        IAuditService auditService,
        IComprobantesConfigService comprobantesConfigService,
        IServiceScopeFactory scopeFactory,
        ITimezoneService timezoneService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _stockService = stockService;
        _auditService = auditService;
        _comprobantesConfigService = comprobantesConfigService;
        _scopeFactory = scopeFactory;
        _timezoneService = timezoneService;
    }

    /// <summary>
    /// POST /api/tenants/ventas — Registra una nueva venta (flujo normal del POS).
    /// Req 9.1: Excluir productos Insumo de la selección.
    /// Req 9.2: Crear registros Venta + DetalleVentas.
    /// Req 9.3: Generar Ticket Interno sin validación SRI.
    /// Req 9.4: Respetar MostrarBotonCliente para ClienteId opcional.
    /// Req 9.5: Respetar el indicador ImpresionAutomaticaTicket.
    /// Req 9.6: Total = suma(Cantidad × PrecioRealCobrado) con precios por volumen.
    /// Req 9.7: Bitácora de auditoría de la venta.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = "CanSell")]
    public async Task<IActionResult> CrearVenta([FromBody] CrearVentaRequest request)
    {
        var comercioId = GetComercioId();
        var usuarioId = GetUsuarioId();

        // ── Validar la solicitud ─────────────────────────────────────────────
        if (request.Lineas is null || request.Lineas.Count == 0)
            return BadRequest(new { error = "La venta debe contener al menos una línea.", code = "VENTA_EMPTY" });

        // Validar TipoComprobante — normalizar valores legacy y validar contra configuración del comercio
        var tipoComprobanteRaw = request.TipoComprobante ?? "Ticket Digital";
        var tipoComprobante = _comprobantesConfigService.NormalizarTipoComprobante(tipoComprobanteRaw);

        // Req 6.10: Validar que el tipo esté habilitado para el comercio
        var tipoHabilitado = await _comprobantesConfigService.EsTipoHabilitadoAsync(comercioId, tipoComprobante);
        if (!tipoHabilitado)
            return BadRequest(new { error = $"El tipo de comprobante '{tipoComprobante}' no está habilitado para este comercio.", code = "TIPO_COMPROBANTE_NO_HABILITADO" });

        // ── Validar MetodoPago (Req 22.1, 22.2) ─────────────────────────────
        var metodoPago = request.MetodoPago ?? "Efectivo";
        var metodosValidos = new[] { "Efectivo", "TarjetaCredito", "TarjetaDebito", "Transferencia" };
        if (!metodosValidos.Contains(metodoPago))
            return BadRequest(new { error = "MetodoPago inválido. Valores permitidos: Efectivo, TarjetaCredito, TarjetaDebito, Transferencia.", code = "INVALID_METODO_PAGO" });

        // ── Validar CuotasMeses (Req 22.5, 22.6) ────────────────────────────
        var cuotasMeses = request.CuotasMeses;
        var cuotasPermitidas = new[] { 0, 3, 6, 9, 12, 18 };
        if (!cuotasPermitidas.Contains(cuotasMeses))
            return BadRequest(new { error = "CuotasMeses inválido. Valores permitidos: 0, 3, 6, 9, 12, 18.", code = "INVALID_CUOTAS" });

        // Req 22.5: Los pagos diferidos solo se permiten con TarjetaCredito
        if (cuotasMeses > 0 && metodoPago != "TarjetaCredito")
            return BadRequest(new { error = "Los pagos diferidos (cuotas) solo están disponibles con Tarjeta de Crédito.", code = "CUOTAS_ONLY_CREDIT_CARD" });

        // ── Validar ReferenciaTransaccion (Req 22.8) ────────────────────────
        // ReferenciaTransaccion es opcional, pero solo relevante para pagos con tarjeta/transferencia
        if (!string.IsNullOrWhiteSpace(request.ReferenciaTransaccion)
            && metodoPago == "Efectivo")
            return BadRequest(new { error = "ReferenciaTransaccion no aplica para pagos en efectivo.", code = "REFERENCIA_NOT_APPLICABLE" });

        // ── Validar que la sucursal pertenece al tenant ─────────────────────
        var sucursalExists = await _db.Sucursales
            .AnyAsync(s => s.Id == request.SucursalId && s.ComercioId == comercioId);

        if (!sucursalExists)
            return BadRequest(new { error = "La sucursal no pertenece al comercio.", code = "INVALID_SUCURSAL" });

        // ── Cargar ConfiguracionesSucursal (fuente de verdad para toggles de sucursal) ──
        var configSucursal = await _db.ConfiguracionesSucursal
            .FirstOrDefaultAsync(cs => cs.SucursalId == request.SucursalId);

        // Req 9.4: Validar ClienteId solo si MostrarBotonCliente es true y se envió ClienteId
        if (request.ClienteId.HasValue)
        {
            if (configSucursal?.MostrarBotonCliente != true)
                return BadRequest(new { error = "La configuración del comercio no permite asociar clientes a ventas.", code = "CLIENTE_NOT_ALLOWED" });

            var clienteExists = await _db.Clientes
                .AnyAsync(c => c.Id == request.ClienteId.Value && c.ComercioId == comercioId);

            if (!clienteExists)
                return BadRequest(new { error = "El cliente no existe o no pertenece al comercio.", code = "INVALID_CLIENTE" });
        }

        // ── Cargar y validar productos ───────────────────────────────────────
        var productoIds = request.Lineas.Select(l => l.ProductoId).Distinct().ToList();

        var productos = await _db.Productos
            .Where(p => productoIds.Contains(p.Id) && p.ComercioId == comercioId)
            .Include(p => p.PreciosVolumen)
            .ToListAsync();

        // Verificar que todos los productos existen y pertenecen al tenant
        var productosDict = productos.ToDictionary(p => p.Id);
        foreach (var productoId in productoIds)
        {
            if (!productosDict.ContainsKey(productoId))
                return BadRequest(new { error = $"Producto con Id {productoId} no encontrado.", code = "PRODUCTO_NOT_FOUND" });
        }

        // Req 9.1: Excluir productos Insumo
        var insumos = productos.Where(p => p.TipoArticulo == "Insumo").ToList();
        if (insumos.Count > 0)
            return BadRequest(new { error = $"Los productos de tipo Insumo no pueden ser vendidos directamente: {string.Join(", ", insumos.Select(i => i.Nombre))}.", code = "INSUMO_NOT_SELLABLE" });

        // ── Validar PrecioRealCobrado: positividad y precisión (Req 2.4, 2.5) ──
        foreach (var linea in request.Lineas)
        {
            if (linea.PrecioRealCobrado.HasValue)
            {
                if (linea.PrecioRealCobrado.Value <= 0)
                    return BadRequest(new { error = "El precio negociado debe ser mayor a cero.", code = "PRECIO_MUST_BE_POSITIVE" });

                if (linea.PrecioRealCobrado.Value != Math.Round(linea.PrecioRealCobrado.Value, 2))
                    return BadRequest(new { error = "El precio negociado no debe tener más de 2 decimales.", code = "PRECIO_INVALID_PRECISION" });
            }
        }

        // ── Validar toggle/bar escolar para precios negociados (Req 3.1–3.5) ──
        var tieneLineasNegociadas = request.Lineas.Any(l => l.PrecioRealCobrado.HasValue);

        if (tieneLineasNegociadas)
        {
            // EsBarEscolar tiene prioridad sobre el toggle
            if (configSucursal?.EsBarEscolar == true)
                return BadRequest(new { error = "La sucursal no permite precios negociados. Active el toggle PermitePrecioNegociado en la configuración.", code = "PRECIO_NEGOCIADO_NOT_ALLOWED" });

            if (configSucursal?.PermitePrecioNegociado != true)
                return BadRequest(new { error = "La sucursal no permite precios negociados. Active el toggle PermitePrecioNegociado en la configuración.", code = "PRECIO_NEGOCIADO_NOT_ALLOWED" });
        }

        // ── Validar precio mínimo (Req 4.1–4.6) ─────────────────────────────
        foreach (var linea in request.Lineas)
        {
            if (linea.PrecioRealCobrado.HasValue)
            {
                var producto = productosDict[linea.ProductoId];
                if (producto.PrecioMinimo > 0 && linea.PrecioRealCobrado.Value < producto.PrecioMinimo)
                    return BadRequest(new { error = $"El precio {linea.PrecioRealCobrado.Value} para '{producto.Nombre}' es inferior al mínimo permitido ({producto.PrecioMinimo}).", code = "PRECIO_BELOW_MINIMUM" });
            }
        }

        // ── Calcular precios y construir líneas de detalle ──────────────────
        var detalles = new List<DetalleVenta>();

        foreach (var linea in request.Lineas)
        {
            if (linea.Cantidad <= 0)
                return BadRequest(new { error = "La cantidad debe ser mayor a 0.", code = "INVALID_CANTIDAD" });

            var producto = productosDict[linea.ProductoId];

            // Req 9.6: Aplicar precios por volumen con PricingHelper
            var reglasVolumen = producto.PreciosVolumen
                .Select(pv => (pv.CantidadMinima, pv.PrecioEspecial))
                .ToList();

            var precioCalculado = PricingHelper.DeterminarPrecioEfectivo(
                producto.PrecioLista,
                linea.Cantidad,
                reglasVolumen);

            // Req 2.2, 2.3: Usar PrecioRealCobrado si se envió; de lo contrario, el precio calculado
            var precioEfectivo = linea.PrecioRealCobrado ?? precioCalculado;

            detalles.Add(new DetalleVenta
            {
                ProductoId = linea.ProductoId,
                Cantidad = linea.Cantidad,
                PrecioRealCobrado = precioEfectivo
            });
        }

        // Req 9.6: Total = suma(Cantidad × PrecioRealCobrado)
        var total = detalles.Sum(d => d.Cantidad * d.PrecioRealCobrado);

        // ── Transaccion_Venta: descuento de stock, cabecera, detalles y bitácora ──
        // Si se sale sin CommitAsync (STOCK_ERROR o excepción), el dispose revierte todo.
        await using var tx = await _db.Database.BeginTransactionAsync();

        // ── Descontar stock por cada línea de detalle ───────────────────────
        foreach (var detalle in detalles)
        {
            var producto = productosDict[detalle.ProductoId];

            if (!producto.ManejaStock)
                continue;

            StockResult stockResult;
            if (producto.TipoArticulo == "Venta Directa")
            {
                stockResult = await _stockService.DecrementarStockVentaDirectaAsync(
                    detalle.ProductoId, request.SucursalId, detalle.Cantidad, comercioId);
            }
            else // Ensamblado
            {
                stockResult = await _stockService.DecrementarStockEnsambladoAsync(
                    detalle.ProductoId, request.SucursalId, detalle.Cantidad, comercioId);
            }

            if (!stockResult.Success)
                return Conflict(new { error = $"Error de stock para producto '{producto.Nombre}': {stockResult.Error}", code = "STOCK_ERROR" });
        }

        // ── Crear registro Venta ─────────────────────────────────────────────
        // Req 22.6: Calcular ValorCuota cuando CuotasMeses > 0
        decimal? valorCuota = cuotasMeses > 0
            ? Math.Round(total / cuotasMeses, 2)
            : null;

        var venta = new Venta
        {
            ComercioId = comercioId,
            SucursalId = request.SucursalId,
            UsuarioId = usuarioId,
            ClienteId = request.ClienteId,
            Total = total,
            TipoComprobante = tipoComprobante,
            MetodoPago = metodoPago,
            CuotasMeses = cuotasMeses,
            ValorCuota = valorCuota,
            ReferenciaTransaccion = string.IsNullOrWhiteSpace(request.ReferenciaTransaccion) ? null : request.ReferenciaTransaccion,
            FechaVenta = DateTime.UtcNow,
            Detalles = detalles
        };

        _db.Ventas.Add(venta);
        await _db.SaveChangesAsync();

        // ── Req 9.7 + Req 6.1–6.3: Bitácora con información de precio negociado ───
        // Determinar si alguna línea usó un precio negociado por el usuario
        var usoPrecioNegociado = request.Lineas.Any(l => l.PrecioRealCobrado.HasValue);

        // Construir líneas de detalle de auditoría con precios comparativos
        var auditDetalles = request.Lineas.Select((linea, index) =>
        {
            var producto = productosDict[linea.ProductoId];
            var reglasVolumen = producto.PreciosVolumen
                .Select(pv => (pv.CantidadMinima, pv.PrecioEspecial))
                .ToList();
            var precioCalculado = PricingHelper.DeterminarPrecioEfectivo(
                producto.PrecioLista,
                linea.Cantidad,
                reglasVolumen);

            return new
            {
                detalles[index].ProductoId,
                detalles[index].Cantidad,
                PrecioRealCobrado = detalles[index].PrecioRealCobrado,
                PrecioCalculado = precioCalculado
            };
        }).ToList();

        await _auditService.RegistrarAsync(
            comercioId,
            usuarioId,
            "Crear",
            "Ventas",
            venta.Id.ToString(),
            null,
            new
            {
                venta.Id,
                venta.ComercioId,
                venta.SucursalId,
                venta.UsuarioId,
                venta.ClienteId,
                venta.Total,
                venta.TipoComprobante,
                venta.MetodoPago,
                venta.CuotasMeses,
                venta.ValorCuota,
                venta.ReferenciaTransaccion,
                venta.FechaVenta,
                usoPrecioNegociado,
                Detalles = auditDetalles
            });

        // Confirma la transacción: stock, venta, detalles y bitácora se guardan juntos
        await tx.CommitAsync();

        // ── Construir respuesta ──────────────────────────────────────────────
        var response = new VentaResponse(
            Id: venta.Id,
            ComercioId: venta.ComercioId,
            SucursalId: venta.SucursalId,
            UsuarioId: venta.UsuarioId,
            ClienteId: venta.ClienteId,
            Total: venta.Total,
            TipoComprobante: venta.TipoComprobante,
            MetodoPago: venta.MetodoPago,
            CuotasMeses: venta.CuotasMeses,
            ValorCuota: venta.ValorCuota,
            ReferenciaTransaccion: venta.ReferenciaTransaccion,
            FechaVenta: venta.FechaVenta,
            ImpresionAutomatica: configSucursal?.ImpresionAutomaticaTicket ?? false,
            MostrarBotonCliente: configSucursal?.MostrarBotonCliente ?? false,
            Detalles: detalles.Select(d => new DetalleVentaDto(
                Id: d.Id,
                ProductoId: d.ProductoId,
                ProductoNombre: productosDict[d.ProductoId].Nombre,
                Cantidad: d.Cantidad,
                PrecioRealCobrado: d.PrecioRealCobrado,
                Subtotal: d.Cantidad * d.PrecioRealCobrado
            )).ToList());

        return CreatedAtAction(nameof(GetById), new { id = venta.Id }, response);
    }

    /// <summary>
    /// POST /api/tenants/ventas/bar-escolar — Registra una venta rápida en modo Bar Escolar.
    /// Req 10.1: Se activa cuando ConfiguracionesSucursal.EsBarEscolar = TRUE.
    /// Req 10.2: Cantidad = 1, PrecioLista, sin pantallas de confirmación intermedias.
    /// Req 10.3: Sin ClienteId, TipoComprobante = "Ticket Interno".
    /// Req 10.4: Descuento de stock basado en BOM para productos Ensamblado.
    /// Req 10.5: Descuento directo de stock para productos Venta Directa.
    /// </summary>
    [HttpPost("bar-escolar")]
    [Authorize(Policy = "CanSell")]
    public async Task<IActionResult> CrearVentaBarEscolar([FromBody] CrearVentaBarEscolarRequest request)
    {
        var comercioId = GetComercioId();
        var usuarioId = GetUsuarioId();

        // ── Validar que EsBarEscolar está habilitado (leer de ConfiguracionesSucursal) ──
        var configSucursal = await _db.ConfiguracionesSucursal
            .FirstOrDefaultAsync(cs => cs.SucursalId == request.SucursalId);

        if (configSucursal?.EsBarEscolar != true)
            return StatusCode(403, new { error = "El modo Bar Escolar no está habilitado para este comercio.", code = "BAR_ESCOLAR_DISABLED" });

        // ── Validar que la sucursal pertenece al tenant ─────────────────────
        var sucursalExists = await _db.Sucursales
            .AnyAsync(s => s.Id == request.SucursalId && s.ComercioId == comercioId);

        if (!sucursalExists)
            return BadRequest(new { error = "La sucursal no pertenece al comercio.", code = "INVALID_SUCURSAL" });

        // ── Validar que el producto existe, pertenece al tenant y no es Insumo ──
        var producto = await _db.Productos
            .FirstOrDefaultAsync(p => p.Id == request.ProductoId && p.ComercioId == comercioId);

        if (producto is null)
            return BadRequest(new { error = $"Producto con Id {request.ProductoId} no encontrado.", code = "PRODUCTO_NOT_FOUND" });

        if (producto.TipoArticulo == "Insumo")
            return BadRequest(new { error = $"Los productos de tipo Insumo no pueden ser vendidos en modo Bar Escolar.", code = "INSUMO_NOT_SELLABLE" });

        // ── Transaccion_Venta: descuento de stock, cabecera, detalle y bitácora ──
        // Si se sale sin CommitAsync (STOCK_ERROR o excepción), el dispose revierte todo.
        await using var tx = await _db.Database.BeginTransactionAsync();

        // ── Descontar stock ──────────────────────────────────────────────────
        if (producto.ManejaStock)
        {
            StockResult stockResult;
            if (producto.TipoArticulo == "Venta Directa")
            {
                stockResult = await _stockService.DecrementarStockVentaDirectaAsync(
                    producto.Id, request.SucursalId, 1, comercioId);
            }
            else // Ensamblado
            {
                stockResult = await _stockService.DecrementarStockEnsambladoAsync(
                    producto.Id, request.SucursalId, 1, comercioId);
            }

            if (!stockResult.Success)
                return Conflict(new { error = $"Error de stock para producto '{producto.Nombre}': {stockResult.Error}", code = "STOCK_ERROR" });
        }

        // ── Crear registro Venta (Req 10.2, 10.3, 22.2) ─────────────────────
        var total = 1m * producto.PrecioLista;

        var detalle = new DetalleVenta
        {
            ProductoId = producto.Id,
            Cantidad = 1,
            PrecioRealCobrado = producto.PrecioLista
        };

        var venta = new Venta
        {
            ComercioId = comercioId,
            SucursalId = request.SucursalId,
            UsuarioId = usuarioId,
            ClienteId = null,
            Total = total,
            TipoComprobante = "Ticket Interno",
            MetodoPago = "Efectivo",
            CuotasMeses = 0,
            ValorCuota = null,
            ReferenciaTransaccion = null,
            FechaVenta = DateTime.UtcNow,
            Detalles = new List<DetalleVenta> { detalle }
        };

        _db.Ventas.Add(venta);
        await _db.SaveChangesAsync();

        // ── Bitácora de auditoría ────────────────────────────────────────────
        await _auditService.RegistrarAsync(
            comercioId,
            usuarioId,
            "Crear",
            "Ventas",
            venta.Id.ToString(),
            null,
            new
            {
                venta.Id,
                venta.ComercioId,
                venta.SucursalId,
                venta.UsuarioId,
                venta.ClienteId,
                venta.Total,
                venta.TipoComprobante,
                venta.MetodoPago,
                venta.CuotasMeses,
                venta.ValorCuota,
                venta.ReferenciaTransaccion,
                venta.FechaVenta,
                Modo = "BarEscolar",
                Detalles = new[] { new { detalle.ProductoId, detalle.Cantidad, detalle.PrecioRealCobrado } }
            });

        // Confirma la transacción: stock, venta, detalle y bitácora se guardan juntos
        await tx.CommitAsync();

        // ── Construir respuesta ──────────────────────────────────────────────
        var barResponse = new VentaResponse(
            Id: venta.Id,
            ComercioId: venta.ComercioId,
            SucursalId: venta.SucursalId,
            UsuarioId: venta.UsuarioId,
            ClienteId: venta.ClienteId,
            Total: venta.Total,
            TipoComprobante: venta.TipoComprobante,
            MetodoPago: venta.MetodoPago,
            CuotasMeses: venta.CuotasMeses,
            ValorCuota: venta.ValorCuota,
            ReferenciaTransaccion: venta.ReferenciaTransaccion,
            FechaVenta: venta.FechaVenta,
            ImpresionAutomatica: configSucursal?.ImpresionAutomaticaTicket ?? false,
            MostrarBotonCliente: false,
            Detalles: new List<DetalleVentaDto>
            {
                new DetalleVentaDto(
                    Id: detalle.Id,
                    ProductoId: detalle.ProductoId,
                    ProductoNombre: producto.Nombre,
                    Cantidad: detalle.Cantidad,
                    PrecioRealCobrado: detalle.PrecioRealCobrado,
                    Subtotal: detalle.Cantidad * detalle.PrecioRealCobrado)
            });

        return CreatedAtAction(nameof(GetById), new { id = venta.Id }, barResponse);
    }

    /// <summary>
    /// GET /api/tenants/ventas — Lista el historial de ventas del tenant.
    /// Req 4.6: Retorna 403 si el Cajero no tiene MostrarVentasAlCajero habilitado.
    /// Req 4.7: Valida el toggle consultando ConfiguracionesSucursal de la sucursal del Cajero.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Policies.CanViewVentas)]
    public async Task<IActionResult> GetAll([FromQuery] int? sucursalId, [FromQuery] DateTime? desde, [FromQuery] DateTime? hasta)
    {
        var comercioId = GetComercioId();

        // ── Req 4.6, 4.7: Validar visibilidad de ventas para Cajeros ─────────
        var rol = User.FindFirstValue(ClaimTypes.Role) ?? User.FindFirstValue("role");
        if (rol == "Cajero")
        {
            var cajeroSucursalId = _tenantContext.SucursalId;
            if (cajeroSucursalId.HasValue)
            {
                var configSucursal = await _db.ConfiguracionesSucursal
                    .FirstOrDefaultAsync(cs => cs.SucursalId == cajeroSucursalId.Value);

                if (configSucursal == null || !configSucursal.MostrarVentasAlCajero)
                {
                    // Req 3.4: Registrar violación de acceso en auditoría de seguridad
                    var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                    LogAccessViolation(
                        comercioId, GetUsuarioId(), ipAddress,
                        HttpContext.Request.Path.ToString(),
                        "Cajero intentó acceder a ventas con MostrarVentasAlCajero deshabilitado");

                    return StatusCode(403, new { code = "VENTAS_VISIBILITY_RESTRICTED", error = "No tiene autorización para ver las ventas" });
                }
            }
            else
            {
                // Si el Cajero no tiene sucursal asignada, denegar acceso por seguridad
                var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                LogAccessViolation(
                    comercioId, GetUsuarioId(), ipAddress,
                    HttpContext.Request.Path.ToString(),
                    "Cajero sin sucursal asignada intentó acceder a ventas");

                return StatusCode(403, new { code = "VENTAS_VISIBILITY_RESTRICTED", error = "No tiene autorización para ver las ventas" });
            }
        }

        var query = _db.Ventas
            .Where(v => v.ComercioId == comercioId);

        if (sucursalId.HasValue)
            query = query.Where(v => v.SucursalId == sucursalId.Value);

        // Normalizar fechas de filtro a UTC usando la zona horaria del usuario
        var desdeUtc = HttpContext.NormalizarFiltroFechaAUtc(desde, _timezoneService);
        var hastaUtc = HttpContext.NormalizarFiltroFechaHastaAUtc(hasta, _timezoneService);

        if (desdeUtc.HasValue)
            query = query.Where(v => v.FechaVenta >= desdeUtc.Value);

        if (hastaUtc.HasValue)
            query = query.Where(v => v.FechaVenta <= hastaUtc.Value);

        var ventas = await query
            .OrderByDescending(v => v.FechaVenta)
            .Select(v => new VentaListDto(
                v.Id,
                v.SucursalId,
                v.UsuarioId,
                v.ClienteId,
                v.Total,
                v.TipoComprobante,
                v.EstadoSRI,
                v.FechaVenta))
            .ToListAsync();

        return Ok(ventas);
    }

    /// <summary>
    /// GET /api/tenants/ventas/{id} — Obtiene el detalle de una venta con sus líneas.
    /// Req 6.11: Dueño, Gerente y Supervisor leen cualquier venta del comercio.
    /// Req 6.12: el Cajero solo lee las ventas que registró; una ajena responde 404 NOT_FOUND y se audita.
    /// Req 6.13: la regla del Cajero no depende de MostrarVentasAlCajero (el POS imprime el ticket tras vender).
    /// </summary>
    [HttpGet("{id:int}")]
    [Authorize(Policy = Policies.CanViewVentas)]
    public async Task<IActionResult> GetById(int id)
    {
        var comercioId = GetComercioId();

        var venta = await _db.Ventas
            .Where(v => v.Id == id && v.ComercioId == comercioId)
            .Include(v => v.Detalles)
                .ThenInclude(d => d.Producto)
            .FirstOrDefaultAsync();

        var rol = User.FindFirstValue(ClaimTypes.Role) ?? User.FindFirstValue("role");
        var esCajero = rol == "Cajero";

        if (venta is null)
        {
            // Al Cajero se le responde igual que ante una venta ajena, para no revelar su existencia.
            return NotFound(esCajero
                ? new { error = "Venta no encontrada.", code = "NOT_FOUND" }
                : new { error = "Venta no encontrada.", code = "VENTA_NOT_FOUND" });
        }

        // Req 6.12: el Cajero solo accede a las ventas que él registró.
        if (esCajero)
        {
            var actorId = GetUsuarioId();
            if (venta.UsuarioId != actorId)
            {
                await _auditService.RegistrarAsync(
                    comercioId,
                    actorId,
                    "AccesoDenegado",
                    "Ventas",
                    venta.Id.ToString(),
                    null,
                    new
                    {
                        Motivo = "Cajero intentó leer una venta registrada por otro usuario",
                        VentaId = venta.Id
                    });

                return NotFound(new { error = "Venta no encontrada.", code = "NOT_FOUND" });
            }
        }

        var configSucursal = await _db.ConfiguracionesSucursal
            .FirstOrDefaultAsync(cs => cs.SucursalId == venta.SucursalId);

        var response = new VentaResponse(
            Id: venta.Id,
            ComercioId: venta.ComercioId,
            SucursalId: venta.SucursalId,
            UsuarioId: venta.UsuarioId,
            ClienteId: venta.ClienteId,
            Total: venta.Total,
            TipoComprobante: venta.TipoComprobante,
            MetodoPago: venta.MetodoPago,
            CuotasMeses: venta.CuotasMeses,
            ValorCuota: venta.ValorCuota,
            ReferenciaTransaccion: venta.ReferenciaTransaccion,
            FechaVenta: venta.FechaVenta,
            ImpresionAutomatica: configSucursal?.ImpresionAutomaticaTicket ?? false,
            MostrarBotonCliente: configSucursal?.MostrarBotonCliente ?? false,
            Detalles: venta.Detalles.Select(d => new DetalleVentaDto(
                Id: d.Id,
                ProductoId: d.ProductoId,
                ProductoNombre: d.Producto.Nombre,
                Cantidad: d.Cantidad,
                PrecioRealCobrado: d.PrecioRealCobrado,
                Subtotal: d.Cantidad * d.PrecioRealCobrado
            )).ToList());

        return Ok(response);
    }

    private int GetComercioId() =>
        _tenantContext.ComercioId
            ?? throw new UnauthorizedAccessException("ComercioId not available in tenant context.");

    private int GetUsuarioId() =>
        int.Parse(User.FindFirstValue("sub")!);

    /// <summary>
    /// Registra una violación de acceso en la auditoría de seguridad (Req 3.4) como
    /// fire-and-forget, sin afectar la latencia de la respuesta 403.
    ///
    /// Crea su PROPIO scope de DI (igual que AuthController.LogFailedLoginAsync y los
    /// middlewares de seguridad) y resuelve un ISecurityAuditService con su propio AppDbContext.
    /// Así la auditoría sobrevive al request sin tocar el AppDbContext Scoped ya dispuesto,
    /// evitando el ObjectDisposedException. Los valores se reciben por parámetro (capturados por
    /// valor) para no referenciar estado del request desde la tarea en segundo plano.
    /// </summary>
    private void LogAccessViolation(int comercioId, int usuarioId, string ipAddress, string path, string reason)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var securityAuditService = scope.ServiceProvider.GetRequiredService<ISecurityAuditService>();
                await securityAuditService.LogAccessViolationAsync(comercioId, usuarioId, ipAddress, path, reason);
            }
            catch
            {
                // La auditoría de seguridad nunca debe romper el flujo del request; se ignora el fallo.
            }
        });
    }
}
