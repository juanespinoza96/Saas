namespace SaasPOS.Application.DTOs;

/// <summary>
/// Vista de producto para gestión (Dueño y Gerente): incluye costo de producción y precio mínimo.
/// </summary>
public sealed record ProductoGestionDto(
    int Id,
    string Nombre,
    string TipoArticulo,
    int? CategoriaId,
    string? ValoresDinamicos,
    bool ManejaStock,
    string? UnidadMedida,
    decimal CostoProduccion,
    decimal PrecioLista,
    decimal PrecioMinimo);

/// <summary>
/// Vista de producto para venta (Cajero): sin costo de producción; conserva precio de lista y mínimo.
/// </summary>
public sealed record ProductoVentaDto(
    int Id,
    string Nombre,
    string TipoArticulo,
    int? CategoriaId,
    string? ValoresDinamicos,
    bool ManejaStock,
    string? UnidadMedida,
    decimal PrecioLista,
    decimal PrecioMinimo);

/// <summary>
/// Vista de producto para inventario (Bodeguero): sin ningún campo de precio.
/// </summary>
public sealed record ProductoInventarioDto(
    int Id,
    string Nombre,
    string TipoArticulo,
    int? CategoriaId,
    string? ValoresDinamicos,
    bool ManejaStock,
    string? UnidadMedida);
