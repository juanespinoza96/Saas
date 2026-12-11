using System.Text.Json;
using FsCheck;
using FsCheck.Xunit;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.Helpers;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Generadores de productos para las propiedades del mapeo por rol.
/// </summary>
public static class ProductoGeneradores
{
    private static readonly string[] Tipos = { "Venta Directa", "Insumo", "Ensamblado" };

    /// <summary>Producto aleatorio con tipo de artículo y precios variados.</summary>
    public static Gen<ProductoDto> Producto() =>
        from id in Gen.Choose(1, 10000)
        from tipo in Gen.Elements(Tipos)
        from costo in Gen.Choose(0, 100000)
        from lista in Gen.Choose(0, 100000)
        from minimo in Gen.Choose(0, 100000)
        from maneja in Gen.Elements(true, false)
        select new ProductoDto(id, "Producto " + id, tipo, null, null, maneja, "und",
            costo / 100m, lista / 100m, minimo / 100m);

    public static Arbitrary<ProductoDto[]> ListaProductos() =>
        Gen.ArrayOf(Producto()).ToArbitrary();
}

/// <summary>
/// Property-based tests del mapeo de productos por rol (ProductoMapper).
/// Feature: control-acceso-por-rol-en-rutas
/// </summary>
public class ProductoMapperPropertyTests
{
    private static readonly string[] CamposPrecio = { "costoProduccion", "precioLista", "precioMinimo" };

    /// <summary>Nombres de propiedades JSON (camelCase) del objeto serializado.</summary>
    private static HashSet<string> CamposJson(object dto)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(dto, dto.GetType(),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        return doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
    }

    /// <summary>Nombres de propiedades por reflexión (camelCase).</summary>
    private static HashSet<string> CamposReflexion(object dto) =>
        dto.GetType().GetProperties()
            .Select(p => char.ToLowerInvariant(p.Name[0]) + p.Name[1..])
            .ToHashSet();

    /// <summary>
    /// Property 6: Los DTO de producto no exponen precios no autorizados.
    /// **Validates: Requirements 7.1, 7.2, 7.3, 7.5**
    /// </summary>
    [Property(MaxTest = 100, Arbitrary = new[] { typeof(ProductoArbs) })]
    public bool Property6_DtoNoExponePreciosNoAutorizados(ProductoDto[] productos)
    {
        // Supervisor (y roles sin acceso): sin catálogo
        foreach (var rol in new[] { "Supervisor", "SuperAdmin", "Desconocido", "" })
        {
            if (ProductoMapper.PuedeVerCatalogo(rol) || ProductoMapper.ProyectarParaRol(rol, productos) is not null)
                return false;
        }

        var esperadosVisibles = productos.Count(p => p.TipoArticulo != ProductoMapper.TipoInsumo);

        // Dueño y Gerente: ProductoGestionDto con costo
        foreach (var rol in new[] { "Dueño", "Gerente" })
        {
            var r = ProductoMapper.ProyectarParaRol(rol, productos);
            if (r is null || r.Count != esperadosVisibles || !r.All(d => d is ProductoGestionDto)) return false;
            foreach (var d in r)
            {
                var campos = CamposJson(d);
                if (!CamposPrecio.All(campos.Contains) || !CamposPrecio.All(CamposReflexion(d).Contains)) return false;
            }
        }

        // Cajero: sin costoProduccion, con precioLista y precioMinimo
        var cajero = ProductoMapper.ProyectarParaRol("Cajero", productos);
        if (cajero is null || cajero.Count != esperadosVisibles || !cajero.All(d => d is ProductoVentaDto)) return false;
        foreach (var d in cajero)
        {
            var json = CamposJson(d);
            var refl = CamposReflexion(d);
            if (json.Contains("costoProduccion") || refl.Contains("costoProduccion")) return false;
            if (!json.Contains("precioLista") || !json.Contains("precioMinimo")) return false;
        }

        // Bodeguero: ningún campo de precio
        var bodeguero = ProductoMapper.ProyectarParaRol("Bodeguero", productos);
        if (bodeguero is null || bodeguero.Count != esperadosVisibles || !bodeguero.All(d => d is ProductoInventarioDto)) return false;
        foreach (var d in bodeguero)
        {
            var json = CamposJson(d);
            var refl = CamposReflexion(d);
            if (CamposPrecio.Any(c => json.Contains(c) || refl.Contains(c))) return false;
            if (json.Any(c => c.Contains("precio", StringComparison.OrdinalIgnoreCase)
                              || c.Contains("costo", StringComparison.OrdinalIgnoreCase))) return false;
        }

        return true;
    }

    /// <summary>
    /// Property 11: Los insumos no aparecen en el catálogo.
    /// **Validates: Requirements 7.6**
    /// </summary>
    [Property(MaxTest = 100, Arbitrary = new[] { typeof(ProductoArbs) })]
    public bool Property11_InsumosNoAparecenEnCatalogo(ProductoDto[] productos)
    {
        var idsInsumo = productos.Where(p => p.TipoArticulo == ProductoMapper.TipoInsumo)
            .Select(p => p.Id).ToHashSet();
        var idsNoInsumo = productos.Where(p => p.TipoArticulo != ProductoMapper.TipoInsumo)
            .Select(p => p.Id).OrderBy(i => i).ToList();

        foreach (var rol in new[] { "Dueño", "Gerente", "Cajero", "Bodeguero" })
        {
            var r = ProductoMapper.ProyectarParaRol(rol, productos);
            if (r is null) return false;

            var tipos = r.Select(d => d switch
            {
                ProductoGestionDto g => g.TipoArticulo,
                ProductoVentaDto v => v.TipoArticulo,
                ProductoInventarioDto i => i.TipoArticulo,
                _ => "?"
            });
            if (tipos.Any(t => t == ProductoMapper.TipoInsumo || t == "?")) return false;

            // Los no insumo se conservan (mismo conjunto de ids)
            var ids = r.Select(d => d switch
            {
                ProductoGestionDto g => g.Id,
                ProductoVentaDto v => v.Id,
                ProductoInventarioDto i => i.Id,
                _ => -1
            }).OrderBy(i => i).ToList();
            if (!ids.SequenceEqual(idsNoInsumo)) return false;
        }

        return true;
    }
}

/// <summary>Registro de generadores para FsCheck.</summary>
public static class ProductoArbs
{
    public static Arbitrary<ProductoDto[]> ListaProductos() => ProductoGeneradores.ListaProductos();
}
