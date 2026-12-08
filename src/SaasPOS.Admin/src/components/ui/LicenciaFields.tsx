/** Métodos de pago admitidos al registrar la licencia */
const METODOS_PAGO = ['Transferencia', 'Efectivo', 'Tarjeta', 'Cheque']

interface LicenciaFieldsProps {
  /** Si se registra la licencia al convertir */
  registrar: boolean
  onRegistrarChange: (value: boolean) => void
  metodoPago: string
  onMetodoPagoChange: (value: string) => void
  referencia: string
  onReferenciaChange: (value: string) => void
  /** Monto de la licencia (Plan.Precio) del plan elegido; se muestra como informativo */
  montoLicencia?: number
  disabled?: boolean
}

/** Campos opcionales para registrar el pago de la licencia (pago único) al convertir */
export function LicenciaFields({
  registrar,
  onRegistrarChange,
  metodoPago,
  onMetodoPagoChange,
  referencia,
  onReferenciaChange,
  montoLicencia,
  disabled,
}: LicenciaFieldsProps) {
  const inputClasses =
    'w-full px-3 py-2 rounded-lg border border-gray-300 dark:border-dark-surface bg-white dark:bg-dark-bg text-gray-900 dark:text-dark-text focus:outline-none focus:ring-2 focus:ring-action-confirm'

  return (
    <div className="space-y-3 rounded-lg border border-gray-200 dark:border-dark-surface p-3">
      <label className="flex items-center gap-2 text-sm font-medium text-gray-700 dark:text-dark-text/80">
        <input
          type="checkbox"
          checked={registrar}
          disabled={disabled}
          onChange={(e) => onRegistrarChange(e.target.checked)}
          className="w-4 h-4"
        />
        Registrar pago de la licencia
        {montoLicencia !== undefined && ` ($${montoLicencia}, pago único)`}
      </label>

      {registrar && (
        <>
          <div>
            <label htmlFor="licencia-metodo" className="block text-sm text-gray-700 dark:text-dark-text/80 mb-1">
              Método de pago
            </label>
            <select
              id="licencia-metodo"
              value={metodoPago}
              disabled={disabled}
              onChange={(e) => onMetodoPagoChange(e.target.value)}
              className={inputClasses}
            >
              {METODOS_PAGO.map((m) => (
                <option key={m} value={m}>{m}</option>
              ))}
            </select>
          </div>
          <div>
            <label htmlFor="licencia-referencia" className="block text-sm text-gray-700 dark:text-dark-text/80 mb-1">
              Referencia (opcional)
            </label>
            <input
              id="licencia-referencia"
              type="text"
              value={referencia}
              disabled={disabled}
              maxLength={100}
              onChange={(e) => onReferenciaChange(e.target.value)}
              className={inputClasses}
            />
          </div>
        </>
      )}
    </div>
  )
}
