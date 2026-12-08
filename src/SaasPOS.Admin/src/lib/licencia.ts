import type { LicenciaPagoRequest } from '../types/cobro'

/** Construye el bloque `Licencia` del request, o undefined si no se registra */
export function buildLicencia(
  registrar: boolean,
  metodoPago: string,
  referencia: string,
): LicenciaPagoRequest | undefined {
  if (!registrar) return undefined
  const ref = referencia.trim()
  return { metodoPago, ...(ref ? { referencia: ref } : {}) }
}
