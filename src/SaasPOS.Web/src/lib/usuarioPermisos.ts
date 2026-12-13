/**
 * Réplica en frontend de `UsuarioPermisosPolicy` (backend, SaasPOS.Api/Security).
 * Función pura usada solo para UX (ocultar/desactivar acciones en UsuariosPage).
 * El backend sigue siendo la autoridad y vuelve a validar cada operación.
 * Identificador estable: `UsuarioPermisosPolicy.evaluar` (Req 9.15).
 */

export type AccionUsuario = 'Crear' | 'Desactivar' | 'Activar' | 'Editar' | 'CambiarRol'

export interface DecisionUsuario {
  permitido: boolean
  codigo?: string
  mensaje?: string
}

export interface EvaluarUsuarioParams {
  accion: AccionUsuario
  rolActor: string
  idActor: string
  rolObjetivo?: string
  idObjetivo?: string
  /** Rol que se asignaría (solo relevante en Crear y CambiarRol). */
  rolNuevo?: string | null
  /** El objetivo es el único Dueño del comercio. */
  objetivoEsUnicoDueno?: boolean
}

/** Compara roles ignorando mayúsculas; null o vacío nunca coincide. */
function esRol(rol: string | null | undefined, esperado: string): boolean {
  return !!rol && rol.toLowerCase() === esperado.toLowerCase()
}

function denegar(codigo: string, mensaje: string): DecisionUsuario {
  return { permitido: false, codigo, mensaje }
}

/** Evalúa si el actor puede ejecutar la acción sobre el usuario objetivo. */
export function evaluar(p: EvaluarUsuarioParams): DecisionUsuario {
  const { accion, rolActor, idActor, rolObjetivo, idObjetivo, rolNuevo, objetivoEsUnicoDueno } = p
  const actorEsDueno = esRol(rolActor, 'Dueño')
  const actorEsGerente = esRol(rolActor, 'Gerente')

  // Solo Dueño y Gerente gestionan usuarios
  if (!actorEsDueno && !actorEsGerente) {
    return denegar('ACCION_NO_PERMITIDA', 'No tiene permisos para gestionar usuarios.')
  }

  const hayObjetivo = accion !== 'Crear'
  const objetivoEsDueno = hayObjetivo && esRol(rolObjetivo, 'Dueño')
  const objetivoEsGerente = hayObjetivo && esRol(rolObjetivo, 'Gerente')
  const esMismoUsuario = hayObjetivo && !!idActor && idActor === idObjetivo

  // Nadie puede desactivarse a sí mismo
  if (accion === 'Desactivar' && esMismoUsuario) {
    return denegar('AUTODESACTIVACION_NO_PERMITIDA', 'No puede desactivar su propia cuenta.')
  }

  // No se desactiva al único Dueño del comercio
  if (accion === 'Desactivar' && objetivoEsDueno && objetivoEsUnicoDueno) {
    return denegar('CANNOT_REMOVE_OWNER', 'No se puede desactivar al único Dueño del comercio.')
  }

  // Nadie cambia el rol del Dueño
  if (accion === 'CambiarRol' && objetivoEsDueno) {
    return denegar('CANNOT_CHANGE_OWNER_ROLE', 'No se puede cambiar el rol del Dueño del comercio.')
  }

  // El rol Dueño solo se asigna desde el panel SuperAdmin
  if ((accion === 'Crear' || accion === 'CambiarRol') && esRol(rolNuevo, 'Dueño')) {
    return denegar('ASIGNAR_DUENO_NO_PERMITIDO', 'El rol Dueño solo se asigna desde el panel de administración.')
  }

  if (actorEsGerente) {
    if (objetivoEsDueno) {
      return denegar('GERENTE_NO_GESTIONA_DUENO', 'Un Gerente no puede gestionar al Dueño del comercio.')
    }
    // Un Gerente no edita a otro Gerente; lo hace el Dueño
    if (objetivoEsGerente && !esMismoUsuario && (accion === 'Editar' || accion === 'CambiarRol')) {
      return denegar('GERENTE_NO_EDITA_GERENTE', 'Un Gerente no puede editar a otro Gerente.')
    }
    if (accion === 'CambiarRol' && esMismoUsuario) {
      return denegar('AUTOCAMBIO_ROL_NO_PERMITIDO', 'Un Gerente no puede cambiar su propio rol.')
    }
  }

  return { permitido: true }
}

export const UsuarioPermisosPolicy = { evaluar }
