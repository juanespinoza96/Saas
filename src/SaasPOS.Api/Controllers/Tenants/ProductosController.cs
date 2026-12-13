using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Api.Security;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.Helpers;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;

namespace SaasPOS.Api.Controllers.Tenants;

[ApiController]
[Route("api/tenants/productos")]
public class ProductosController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IAuditService _auditService;

    public ProductosController(
        AppDbContext db,
        ITenantContext tenantContext,
        IAuditService auditService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _auditService = auditService;
    }

    /// <summary>
    /// GET /api/tenants/productos — Lista los productos del comercio autenticado.
    /// Devuelve un DTO distinto según el rol (Dueño/Gerente: gestión; Cajero: venta;
    /// Bodeguero: inventario sin precios). El Supervisor recibe 403 FORBIDDEN.
    /// Excluye los productos de tipo "Insumo".
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Policies.CanViewCatalog)]
    public async Task<IActionResult> GetAll()
    {
        var comercioId = GetComercioId();
        var rol = User.FindFirstValue("role") ?? User.FindFirstValue(ClaimTypes.Role);

        // Defensa en profundidad: la política ya filtra, pero el mapeador es la última barrera
        if (!ProductoMapper.PuedeVerCatalogo(rol))
            return StatusCode(403, new { error = "Acceso denegado. Su rol no tiene permiso para este recurso.", code = "FORBIDDEN" });

        var productos = await _db.Productos
            .Where(p => p.ComercioId == comercioId && p.TipoArticulo != ProductoMapper.TipoInsumo)
            .Select(p => new ProductoDto(
                p.Id,
                p.Nombre,
                p.TipoArticulo,
                p.CategoriaId,
                p.ValoresDinamicos,
                p.ManejaStock,
                p.UnidadMedida,
                p.CostoProduccion,
                p.PrecioLista,
                p.PrecioMinimo))
            .ToListAsync();

        return Ok(ProductoMapper.ProyectarParaRol(rol, productos));
    }

    /// <summary>
    /// POST /api/tenants/productos — Crea un nuevo producto.
    /// Valida que el tipo Ensamblado tenga al menos una RecetaProducto (Req 6.5).
    /// Registra la creación en la bitácora de auditoría (Req 6.7).
    /// </summary>
    [HttpPost]
    [Authorize(Policy = "CanManageProducts")]
    public async Task<IActionResult> Create([FromBody] CreateProductoRequest request)
    {
        var comercioId = GetComercioId();
        var usuarioId = GetUsuarioId();

        // Validar TipoArticulo
        var tiposValidos = new[] { "Venta Directa", "Insumo", "Ensamblado" };
        if (!tiposValidos.Contains(request.TipoArticulo))
            return BadRequest(new { error = "TipoArticulo inválido. Valores permitidos: Venta Directa, Insumo, Ensamblado.", code = "INVALID_TIPO_ARTICULO" });

        // Req 6.5: Ensamblado requiere al menos una RecetaProducto; no se puede crear de forma independiente
        if (request.TipoArticulo == "Ensamblado")
            return BadRequest(new { error = "Un producto de tipo Ensamblado requiere al menos un ingrediente en su receta. Use el endpoint de receta después de crear el producto o proporcione receta.", code = "ENSAMBLADO_REQUIRES_RECETA" });

        var producto = new Producto
        {
            ComercioId = comercioId,
            Nombre = request.Nombre,
            TipoArticulo = request.TipoArticulo,
            CategoriaId = request.CategoriaId,
            ValoresDinamicos = request.ValoresDinamicos,
            ManejaStock = request.ManejaStock,
            UnidadMedida = request.UnidadMedida,
            CostoProduccion = request.CostoProduccion,
            PrecioLista = request.PrecioLista,
            PrecioMinimo = request.PrecioMinimo
        };

        _db.Productos.Add(producto);
        await _db.SaveChangesAsync();

        // Req 6.7: Registro de auditoría
        await _auditService.RegistrarAsync(
            comercioId,
            usuarioId,
            "Crear",
            "Productos",
            producto.Id.ToString(),
            null,
            new
            {
                producto.Id,
                producto.Nombre,
                producto.TipoArticulo,
                producto.CategoriaId,
                producto.ValoresDinamicos,
                producto.ManejaStock,
                producto.UnidadMedida,
                producto.CostoProduccion,
                producto.PrecioLista,
                producto.PrecioMinimo
            });

        var dto = new ProductoDto(
            producto.Id,
            producto.Nombre,
            producto.TipoArticulo,
            producto.CategoriaId,
            producto.ValoresDinamicos,
            producto.ManejaStock,
            producto.UnidadMedida,
            producto.CostoProduccion,
            producto.PrecioLista,
            producto.PrecioMinimo);

        return CreatedAtAction(nameof(GetAll), dto);
    }

    /// <summary>
    /// PUT /api/tenants/productos/{id} — Actualiza un producto existente.
    /// Valida que el tipo Ensamblado tenga al menos una RecetaProducto (Req 6.5).
    /// Registra la actualización en la bitácora de auditoría (Req 6.7).
    /// </summary>
    [HttpPut("{id:int}")]
    [Authorize(Policy = "CanManageProducts")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateProductoRequest request)
    {
        var comercioId = GetComercioId();
        var usuarioId = GetUsuarioId();

        var producto = await _db.Productos
            .FirstOrDefaultAsync(p => p.Id == id && p.ComercioId == comercioId);

        if (producto is null)
            return NotFound(new { error = "Producto no encontrado.", code = "PRODUCTO_NOT_FOUND" });

        // Validar TipoArticulo
        var tiposValidos = new[] { "Venta Directa", "Insumo", "Ensamblado" };
        if (!tiposValidos.Contains(request.TipoArticulo))
            return BadRequest(new { error = "TipoArticulo inválido. Valores permitidos: Venta Directa, Insumo, Ensamblado.", code = "INVALID_TIPO_ARTICULO" });

        // Req 6.5: Si se actualiza a Ensamblado, ya debe tener al menos una RecetaProducto
        if (request.TipoArticulo == "Ensamblado")
        {
            var hasReceta = await _db.RecetasProducto.AnyAsync(r => r.ProductoFinalId == id);
            if (!hasReceta)
                return BadRequest(new { error = "Un producto de tipo Ensamblado requiere al menos un ingrediente en su receta.", code = "ENSAMBLADO_REQUIRES_RECETA" });
        }

        // Capturar los valores previos para la auditoría
        var valoresAnteriores = new
        {
            producto.Id,
            producto.Nombre,
            producto.TipoArticulo,
            producto.CategoriaId,
            producto.ValoresDinamicos,
            producto.ManejaStock,
            producto.UnidadMedida,
            producto.CostoProduccion,
            producto.PrecioLista,
            producto.PrecioMinimo
        };

        // Aplicar las actualizaciones
        producto.Nombre = request.Nombre;
        producto.TipoArticulo = request.TipoArticulo;
        producto.CategoriaId = request.CategoriaId;
        producto.ValoresDinamicos = request.ValoresDinamicos;
        producto.ManejaStock = request.ManejaStock;
        producto.UnidadMedida = request.UnidadMedida;
        producto.CostoProduccion = request.CostoProduccion;
        producto.PrecioLista = request.PrecioLista;
        producto.PrecioMinimo = request.PrecioMinimo;

        await _db.SaveChangesAsync();

        // Req 6.7: Registro de auditoría
        await _auditService.RegistrarAsync(
            comercioId,
            usuarioId,
            "Actualizar",
            "Productos",
            producto.Id.ToString(),
            valoresAnteriores,
            new
            {
                producto.Id,
                producto.Nombre,
                producto.TipoArticulo,
                producto.CategoriaId,
                producto.ValoresDinamicos,
                producto.ManejaStock,
                producto.UnidadMedida,
                producto.CostoProduccion,
                producto.PrecioLista,
                producto.PrecioMinimo
            });

        var dto = new ProductoDto(
            producto.Id,
            producto.Nombre,
            producto.TipoArticulo,
            producto.CategoriaId,
            producto.ValoresDinamicos,
            producto.ManejaStock,
            producto.UnidadMedida,
            producto.CostoProduccion,
            producto.PrecioLista,
            producto.PrecioMinimo);

        return Ok(dto);
    }

    /// <summary>
    /// DELETE /api/tenants/productos/{id} — Elimina un producto.
    /// </summary>
    [HttpDelete("{id:int}")]
    [Authorize(Policy = "CanManageProducts")]
    public async Task<IActionResult> Delete(int id)
    {
        var comercioId = GetComercioId();

        var producto = await _db.Productos
            .FirstOrDefaultAsync(p => p.Id == id && p.ComercioId == comercioId);

        if (producto is null)
            return NotFound(new { error = "Producto no encontrado.", code = "PRODUCTO_NOT_FOUND" });

        // Verificar si el producto tiene ventas asociadas
        var hasVentas = await _db.DetalleVentas.AnyAsync(d => d.ProductoId == id);
        if (hasVentas)
            return Conflict(new { error = "No se puede eliminar el producto porque tiene ventas registradas.", code = "PRODUCTO_HAS_VENTAS" });

        _db.Productos.Remove(producto);
        await _db.SaveChangesAsync();

        // Req 15.1: Registro de auditoría de la eliminación del producto
        var usuarioId = GetUsuarioId();
        await _auditService.RegistrarAsync(
            comercioId,
            usuarioId,
            "Eliminar",
            "Productos",
            id.ToString(),
            new { producto.Id, producto.Nombre, producto.TipoArticulo, producto.CategoriaId, producto.PrecioLista, producto.PrecioMinimo },
            null);

        return NoContent();
    }

    /// <summary>
    /// GET /api/tenants/productos/{id}/receta — Obtiene la receta de un producto Ensamblado.
    /// </summary>
    [HttpGet("{id:int}/receta")]
    [Authorize(Policy = Policies.CanViewRecipes)]
    public async Task<IActionResult> GetReceta(int id)
    {
        var comercioId = GetComercioId();

        var producto = await _db.Productos
            .FirstOrDefaultAsync(p => p.Id == id && p.ComercioId == comercioId);

        if (producto is null)
            return NotFound(new { error = "Producto no encontrado.", code = "PRODUCTO_NOT_FOUND" });

        var receta = await _db.RecetasProducto
            .Where(r => r.ProductoFinalId == id)
            .Select(r => new RecetaProductoDto(r.Id, r.ProductoFinalId, r.IngredienteId, r.CantidadRequerida))
            .ToListAsync();

        return Ok(receta);
    }

    /// <summary>
    /// POST /api/tenants/productos/{id}/receta — Define o actualiza la receta de un producto Ensamblado.
    /// Reemplaza todas las entradas de receta existentes por la lista recibida.
    /// </summary>
    [HttpPost("{id:int}/receta")]
    [Authorize(Policy = "CanManageProducts")]
    public async Task<IActionResult> SetReceta(int id, [FromBody] List<CreateRecetaRequest> request)
    {
        var comercioId = GetComercioId();

        var producto = await _db.Productos
            .FirstOrDefaultAsync(p => p.Id == id && p.ComercioId == comercioId);

        if (producto is null)
            return NotFound(new { error = "Producto no encontrado.", code = "PRODUCTO_NOT_FOUND" });

        if (request.Count == 0)
            return BadRequest(new { error = "La receta debe contener al menos un ingrediente.", code = "RECETA_EMPTY" });

        // Validar que todos los ingredientes pertenezcan al mismo comercio
        var ingredienteIds = request.Select(r => r.IngredienteId).ToList();
        var validIngredientes = await _db.Productos
            .Where(p => ingredienteIds.Contains(p.Id) && p.ComercioId == comercioId)
            .Select(p => p.Id)
            .ToListAsync();

        var invalidIds = ingredienteIds.Except(validIngredientes).ToList();
        if (invalidIds.Count > 0)
            return BadRequest(new { error = $"Ingredientes no encontrados o no pertenecen al comercio: {string.Join(", ", invalidIds)}", code = "INVALID_INGREDIENTES" });

        // Eliminar las entradas de receta existentes
        var existingReceta = await _db.RecetasProducto
            .Where(r => r.ProductoFinalId == id)
            .ToListAsync();

        _db.RecetasProducto.RemoveRange(existingReceta);

        // Agregar las nuevas entradas de receta
        var newReceta = request.Select(r => new RecetaProducto
        {
            ProductoFinalId = id,
            IngredienteId = r.IngredienteId,
            CantidadRequerida = r.CantidadRequerida
        }).ToList();

        _db.RecetasProducto.AddRange(newReceta);

        // Si este producto es de tipo Ensamblado o se establece como tal, asegurar que TipoArticulo sea Ensamblado
        if (producto.TipoArticulo != "Ensamblado")
        {
            producto.TipoArticulo = "Ensamblado";
        }

        await _db.SaveChangesAsync();

        var dtos = newReceta.Select(r => new RecetaProductoDto(r.Id, r.ProductoFinalId, r.IngredienteId, r.CantidadRequerida)).ToList();
        return Ok(dtos);
    }

    // ── PreciosVolumen Endpoints (Req 8.1, 8.4) ─────────────────────────────────

    /// <summary>
    /// GET /api/tenants/productos/{id}/precios-volumen — Lista las reglas de precio por volumen de un producto.
    /// </summary>
    [HttpGet("{id:int}/precios-volumen")]
    [Authorize(Policy = Policies.CanViewPreciosVolumen)]
    public async Task<IActionResult> GetPreciosVolumen(int id)
    {
        var comercioId = GetComercioId();

        var producto = await _db.Productos
            .FirstOrDefaultAsync(p => p.Id == id && p.ComercioId == comercioId);

        if (producto is null)
            return NotFound(new { error = "Producto no encontrado.", code = "PRODUCTO_NOT_FOUND" });

        var reglas = await _db.PreciosVolumen
            .Where(pv => pv.ProductoId == id)
            .Select(pv => new PrecioVolumenDto(pv.Id, pv.ProductoId, pv.CantidadMinima, pv.PrecioEspecial))
            .ToListAsync();

        return Ok(reglas);
    }

    /// <summary>
    /// POST /api/tenants/productos/{id}/precios-volumen — Crea una regla de precio por volumen.
    /// Valida que PrecioEspecial >= Producto.PrecioMinimo (Req 8.4).
    /// </summary>
    [HttpPost("{id:int}/precios-volumen")]
    [Authorize(Policy = "CanManageProducts")]
    public async Task<IActionResult> CreatePrecioVolumen(int id, [FromBody] CreatePrecioVolumenRequest request)
    {
        var comercioId = GetComercioId();

        var producto = await _db.Productos
            .FirstOrDefaultAsync(p => p.Id == id && p.ComercioId == comercioId);

        if (producto is null)
            return NotFound(new { error = "Producto no encontrado.", code = "PRODUCTO_NOT_FOUND" });

        if (request.CantidadMinima <= 0)
            return BadRequest(new { error = "La cantidad mínima debe ser mayor a 0.", code = "INVALID_CANTIDAD_MINIMA" });

        if (request.PrecioEspecial <= 0)
            return BadRequest(new { error = "El precio especial debe ser mayor a 0.", code = "INVALID_PRECIO_ESPECIAL" });

        // Req 8.4: PrecioEspecial no debe ser menor que PrecioMinimo
        if (request.PrecioEspecial < producto.PrecioMinimo)
            return UnprocessableEntity(new { error = "El precio especial no puede ser inferior al precio mínimo del producto.", code = "PRECIO_BELOW_MINIMUM" });

        var regla = new PrecioVolumen
        {
            ProductoId = id,
            CantidadMinima = request.CantidadMinima,
            PrecioEspecial = request.PrecioEspecial
        };

        _db.PreciosVolumen.Add(regla);
        await _db.SaveChangesAsync();

        var dto = new PrecioVolumenDto(regla.Id, regla.ProductoId, regla.CantidadMinima, regla.PrecioEspecial);
        return CreatedAtAction(nameof(GetPreciosVolumen), new { id }, dto);
    }

    /// <summary>
    /// DELETE /api/tenants/productos/{id}/precios-volumen/{reglaId} — Elimina una regla de precio por volumen.
    /// </summary>
    [HttpDelete("{id:int}/precios-volumen/{reglaId:int}")]
    [Authorize(Policy = "CanManageProducts")]
    public async Task<IActionResult> DeletePrecioVolumen(int id, int reglaId)
    {
        var comercioId = GetComercioId();

        var producto = await _db.Productos
            .FirstOrDefaultAsync(p => p.Id == id && p.ComercioId == comercioId);

        if (producto is null)
            return NotFound(new { error = "Producto no encontrado.", code = "PRODUCTO_NOT_FOUND" });

        var regla = await _db.PreciosVolumen
            .FirstOrDefaultAsync(pv => pv.Id == reglaId && pv.ProductoId == id);

        if (regla is null)
            return NotFound(new { error = "Regla de precio por volumen no encontrada.", code = "PRECIO_VOLUMEN_NOT_FOUND" });

        _db.PreciosVolumen.Remove(regla);
        await _db.SaveChangesAsync();

        return NoContent();
    }

    /// <summary>
    /// GET /api/tenants/productos/precios-volumen — Obtiene TODOS los precios por volumen
    /// de los productos del comercio autenticado en una sola consulta.
    /// Optimización: elimina la necesidad de N requests individuales por producto.
    /// Retorna un diccionario agrupado por ProductoId.
    /// </summary>
    [HttpGet("precios-volumen")]
    [Authorize(Policy = Policies.CanViewPreciosVolumen)]
    public async Task<IActionResult> GetAllPreciosVolumen()
    {
        var comercioId = GetComercioId();

        // Obtener IDs de productos del comercio actual
        var productIds = await _db.Productos
            .Where(p => p.ComercioId == comercioId)
            .Select(p => p.Id)
            .ToListAsync();

        // Obtener todas las reglas de precios-volumen para esos productos
        var reglas = await _db.PreciosVolumen
            .Where(pv => productIds.Contains(pv.ProductoId))
            .Select(pv => new PrecioVolumenDto(pv.Id, pv.ProductoId, pv.CantidadMinima, pv.PrecioEspecial))
            .ToListAsync();

        // Agrupar por ProductoId para consumo fácil en el frontend
        var agrupado = reglas
            .GroupBy(r => r.ProductoId)
            .ToDictionary(g => g.Key, g => g.ToList());

        return Ok(agrupado);
    }

    private int GetComercioId() =>
        _tenantContext.ComercioId
            ?? throw new UnauthorizedAccessException("ComercioId not available in tenant context.");

    private int GetUsuarioId() =>
        int.Parse(User.FindFirstValue("sub")!);
}
