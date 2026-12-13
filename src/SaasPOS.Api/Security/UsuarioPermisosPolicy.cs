namespace SaasPOS.Api.Security;

/// <summary>Acción solicitada sobre un usuario.</summary>
public enum AccionUsuario { Crear, Desactivar, Activar, Editar, CambiarRol }

/// <summary>Resultado de evaluar una acción; Codigo es un código de error estable.</summary>
public readonly record struct DecisionUsuario(bool Permitido, string? Codigo, string? Mensaje);

/// <summary>
/// Política pura (sin acceso a base de datos) que decide si un actor puede ejecutar
/// una acción sobre un usuario objetivo. Para Crear no existe objetivo: se pasa
/// rolObjetivo vacío e idObjetivo 0.
/// </summary>
public static class UsuarioPermisosPolicy
{
    private const string Dueno = "Dueño";
    private const string Gerente = "Gerente";

    /// <summary>Evalúa la acción y devuelve la decisión con código y mensaje en español si se deniega.</summary>
    public static DecisionUsuario Evaluar(
        AccionUsuario accion,
        string rolActor, int idActor,
        string rolObjetivo, int idObjetivo,
        string? rolNuevo,
        bool objetivoEsUnicoDueno)
    {
        var actorEsDueno = EsRol(rolActor, Dueno);
        var actorEsGerente = EsRol(rolActor, Gerente);

        // Solo Dueño y Gerente gestionan usuarios
        if (!actorEsDueno && !actorEsGerente)
            return Denegar("ACCION_NO_PERMITIDA", "No tiene permisos para gestionar usuarios.");

        // En Crear no hay objetivo existente: los criterios sobre objetivo no aplican
        var hayObjetivo = accion != AccionUsuario.Crear;
        var objetivoEsDueno = hayObjetivo && EsRol(rolObjetivo, Dueno);
        var objetivoEsGerente = hayObjetivo && EsRol(rolObjetivo, Gerente);
        var esMismoUsuario = hayObjetivo && idActor == idObjetivo;

        // Nadie puede desactivarse a sí mismo
        if (accion == AccionUsuario.Desactivar && esMismoUsuario)
            return Denegar("AUTODESACTIVACION_NO_PERMITIDA", "No puede desactivar su propia cuenta.");

        // No se desactiva al único Dueño del comercio
        if (accion == AccionUsuario.Desactivar && objetivoEsDueno && objetivoEsUnicoDueno)
            return Denegar("CANNOT_REMOVE_OWNER", "No se puede desactivar al único Dueño del comercio.");

        // Nadie cambia el rol del Dueño, ni el propio Dueño
        if (accion == AccionUsuario.CambiarRol && objetivoEsDueno)
            return Denegar("CANNOT_CHANGE_OWNER_ROLE", "No se puede cambiar el rol del Dueño del comercio.");

        // El rol Dueño solo se asigna desde el panel SuperAdmin
        if ((accion == AccionUsuario.Crear || accion == AccionUsuario.CambiarRol) && EsRol(rolNuevo, Dueno))
            return Denegar("ASIGNAR_DUENO_NO_PERMITIDO", "El rol Dueño solo se asigna desde el panel de administración.");

        if (actorEsGerente)
        {
            if (objetivoEsDueno)
                return Denegar("GERENTE_NO_GESTIONA_DUENO", "Un Gerente no puede gestionar al Dueño del comercio.");

            // Un Gerente no edita a otro Gerente; lo hace el Dueño
            if (objetivoEsGerente && !esMismoUsuario
                && (accion == AccionUsuario.Editar || accion == AccionUsuario.CambiarRol))
                return Denegar("GERENTE_NO_EDITA_GERENTE", "Un Gerente no puede editar a otro Gerente.");

            if (accion == AccionUsuario.CambiarRol && esMismoUsuario)
                return Denegar("AUTOCAMBIO_ROL_NO_PERMITIDO", "Un Gerente no puede cambiar su propio rol.");
        }

        return new DecisionUsuario(true, null, null);
    }

    /// <summary>Compara roles ignorando mayúsculas; null o vacío nunca coincide.</summary>
    private static bool EsRol(string? rol, string esperado) =>
        !string.IsNullOrEmpty(rol) && string.Equals(rol, esperado, StringComparison.OrdinalIgnoreCase);

    private static DecisionUsuario Denegar(string codigo, string mensaje) =>
        new(false, codigo, mensaje);
}
