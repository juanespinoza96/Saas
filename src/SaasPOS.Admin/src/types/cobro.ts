// Tipos TypeScript para el cobro de licencia (pago único) y mensualidad.
// Alineados con los DTOs C# de SaasPOS.Application/DTOs.

/** Tipo de pago registrado en un comercio */
export type TipoPago = 'Mensualidad' | 'Licencia'

/** Motivo por el que un comercio está suspendido */
export type MotivoSuspension = 'Mora' | 'Administrativa' | 'TrialExpirado'

/** Plan de suscripción: `precio` es la licencia (pago único) y `cuotaMensual` la mensualidad */
export interface PlanDto {
  id: number
  nombre: string
  /** Licencia del plan (pago único) */
  precio: number
  limiteUsuarios: number
  limiteAtributos: number
  /** Mensualidad del plan */
  cuotaMensual: number
}

/** Request de actualización de plan; si `cuotaMensual` no se envía, no cambia */
export interface UpdatePlanRequest {
  precio: number
  limiteUsuarios: number
  limiteAtributos: number
  cuotaMensual?: number
}

/** Pago de un comercio (mensualidad o licencia) */
export interface PagoComercioDto {
  id: number
  comercioId: number
  suscripcionId: number
  montoPagado: number
  /** Fecha del pago (formato DateOnly: YYYY-MM-DD) */
  fechaPago: string
  metodoPago: string
  referencia?: string | null
  registradoPor: number
  tipo: TipoPago
}

/** Pago de la licencia inicial; el monto lo fija el precio del plan vigente */
export interface LicenciaPagoRequest {
  metodoPago: string
  referencia?: string
}

/** Request de alta de comercio (con licencia inicial opcional) */
export interface CreateComercioRequest {
  ruc: string
  razonSocial: string
  planId: number
  usaFacturacionSRI?: boolean
  licencia?: LicenciaPagoRequest
}

/** Resumen del estado de cobro de un comercio */
export interface ResumenCobroDto {
  comercioId: number
  planId: number
  planNombre: string
  /** Licencia del plan vigente (pago único) */
  licenciaPrecio: number
  /** Mensualidad del plan vigente */
  cuotaMensual: number
  /** True si consta un pago de tipo Licencia */
  licenciaPagada: boolean
  /** Monto pagado; si está pendiente, el monto pendiente */
  licenciaMonto: number
  /** Fecha del pago de la licencia (YYYY-MM-DD); null si está pendiente */
  licenciaFechaPago: string | null
  motivoSuspension: MotivoSuspension | null
  comercioEstado: string
  /** Estado de la suscripción más reciente; null si no tiene */
  cuotaEstado: string | null
  cuotaMonto: number | null
  cuotaEsProporcional: boolean | null
  /** Próximo corte (YYYY-MM-DD) */
  proximoCorte: string | null
}
