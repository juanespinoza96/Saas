namespace SaasPOS.Application.Helpers;

/// <summary>Datos mínimos de una solicitud de recuperación Aprobada para evaluar su expiración.</summary>
public readonly record struct SolicitudAprobadaInfo(int Id, DateTime? FechaResolucion, DateTime? FechaExpiracion);

/// <summary>Regla pura de expiración de la contraseña temporal (fuente única).</summary>
public static class TemporalRecuperacion
{
    /// <summary>
    /// Verdadero solo si la solicitud Aprobada más reciente (FechaResolucion desc, luego Id desc)
    /// tiene FechaExpiracion definida y menor o igual que "ahora". Sin solicitudes devuelve falso.
    /// </summary>
    public static bool EstaExpirada(IEnumerable<SolicitudAprobadaInfo> aprobadas, DateTime ahora)
    {
        var tieneAlguna = false;
        SolicitudAprobadaInfo masReciente = default;

        foreach (var s in aprobadas)
        {
            if (!tieneAlguna || EsMasReciente(s, masReciente))
            {
                masReciente = s;
                tieneAlguna = true;
            }
        }

        return tieneAlguna
            && masReciente.FechaExpiracion.HasValue
            && masReciente.FechaExpiracion.Value <= ahora;
    }

    // Una FechaResolucion nula se considera la más antigua; el empate se resuelve por mayor Id.
    private static bool EsMasReciente(SolicitudAprobadaInfo a, SolicitudAprobadaInfo b)
    {
        var cmp = Nullable.Compare(a.FechaResolucion, b.FechaResolucion);
        return cmp > 0 || (cmp == 0 && a.Id > b.Id);
    }
}
