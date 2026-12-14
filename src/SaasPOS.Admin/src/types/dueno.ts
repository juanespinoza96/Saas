/** Tipos del alta del Dueño de un comercio desde el SuperAdmin (camelCase, igual que la API). */

/** Usuario del comercio; coincide con `UsuarioComercioDto` y con el tipo `Usuario` de ComercioDetallePage. */
export interface UsuarioComercio {
  id: number
  nombre: string
  email: string
  rol: string
  activo: boolean
}

/** Cuerpo de POST /api/admin/comercios/{id}/dueno. */
export interface CrearDuenoRequest {
  nombre: string
  email: string
}

/** Respuesta 201 del alta. `tempPassword` solo se entrega en esta respuesta. */
export interface CrearDuenoResponse {
  usuario: UsuarioComercio
  solicitudId: number
  /** Contraseña temporal en texto plano: mantener solo en memoria. */
  tempPassword: string
  /** Fecha de expiración de la temporal (ISO 8601). */
  fechaExpiracion: string
}
