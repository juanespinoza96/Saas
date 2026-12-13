using SaasPOS.Application.DTOs;

namespace SaasPOS.Application.Helpers;

/// <summary>
/// Mapeador de productos por rol: proyecta el producto completo al DTO que le corresponde
/// al rol del solicitante. Función pura, sin acceso a datos.
/// </summary>
public static class ProductoMapper
{
    /// <summary>Tipo de artículo que nunca se expone en el catálogo.</summary>
    public const string TipoInsumo = "Insumo";

    /// <summary>
    /// Indica si el rol puede consultar el catálogo de productos.
    /// Supervisor, SuperAdmin y cualquier rol desconocido quedan fuera.
    /// </summary>
    public static bool PuedeVerCatalogo(string? rol) =>
        rol is "Dueño" or "Gerente" or "Cajero" or "Bodeguero";

    /// <summary>
    /// Proyecta los productos al DTO del rol, excluyendo los de tipo Insumo.
    /// Devuelve null si el rol no puede ver el catálogo.
    /// </summary>
    public static IReadOnlyList<object>? ProyectarParaRol(string? rol, IEnumerable<ProductoDto> productos)
    {
        var visibles = productos.Where(p => p.TipoArticulo != TipoInsumo);

        return rol switch
        {
            "Dueño" or "Gerente" => visibles
                .Select(p => (object)new ProductoGestionDto(
                    p.Id, p.Nombre, p.TipoArticulo, p.CategoriaId, p.ValoresDinamicos,
                    p.ManejaStock, p.UnidadMedida, p.CostoProduccion, p.PrecioLista, p.PrecioMinimo))
                .ToList(),
            "Cajero" => visibles
                .Select(p => (object)new ProductoVentaDto(
                    p.Id, p.Nombre, p.TipoArticulo, p.CategoriaId, p.ValoresDinamicos,
                    p.ManejaStock, p.UnidadMedida, p.PrecioLista, p.PrecioMinimo))
                .ToList(),
            "Bodeguero" => visibles
                .Select(p => (object)new ProductoInventarioDto(
                    p.Id, p.Nombre, p.TipoArticulo, p.CategoriaId, p.ValoresDinamicos,
                    p.ManejaStock, p.UnidadMedida))
                .ToList(),
            _ => null
        };
    }
}
