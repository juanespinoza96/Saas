namespace SaasPOS.Application.DTOs;

/// <summary>Solicitud para crear el Dueño de un comercio desde el SuperAdmin.</summary>
public record CrearDuenoRequest(string Nombre, string Email);
