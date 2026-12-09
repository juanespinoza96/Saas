/**
 * Métodos de pago canónicos. Deben coincidir exactamente con
 * `MetodosPago` del backend (SaasPOS.Domain); el valor enviado a la API
 * es el mismo texto que se muestra al usuario.
 */
export const METODOS_PAGO = ['Transferencia', 'Efectivo', 'Tarjeta', 'Cheque'] as const

export type MetodoPago = (typeof METODOS_PAGO)[number]

/** Método de pago seleccionado por defecto en los formularios */
export const METODO_PAGO_POR_DEFECTO: MetodoPago = 'Transferencia'
