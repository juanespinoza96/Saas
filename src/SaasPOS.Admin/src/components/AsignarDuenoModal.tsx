import { useState, useCallback, useId, type FormEvent } from 'react'
import { Modal } from './ui/Modal'
import { Button } from './ui/Button'
import { ApiError, crearDuenoComercio } from '../lib/api'
import { formatDateTime } from '../lib/dateUtils'
import type { CrearDuenoResponse } from '../types/dueno'

interface AsignarDuenoModalProps {
  isOpen: boolean
  comercioId: number
  comercioNombre: string
  onClose: () => void
  /** Se invoca tras un alta exitosa para que la página recargue sus datos */
  onCreado: () => void
}

/** Mismas reglas que AltaDuenoValidator del backend */
const NOMBRE_MAX = 200
const EMAIL_MAX = 256
const EMAIL_REGEX = /^[^@\s]+@[^@\s]+\.[^@\s]+$/

const MENSAJE_GENERICO = 'No se pudo asignar el Dueño. Intenta de nuevo.'

/** Mensajes en español según el `code` devuelto por la API */
const MENSAJES_POR_CODE: Record<string, string> = {
  OWNER_ALREADY_EXISTS: 'Este comercio ya tiene un Dueño activo.',
  EMAIL_ALREADY_EXISTS: 'Ese correo ya está registrado en otro usuario.',
  COMERCIO_NOT_FOUND: 'El comercio no existe.',
  DATOS_INVALIDOS: 'Los datos ingresados no son válidos. Revisa el nombre y el correo.',
}

const INPUT_CLASSES =
  'w-full px-3 py-2 rounded-lg border border-gray-300 dark:border-dark-surface dark:bg-dark-bg dark:text-dark-text focus:ring-2 focus:ring-action-confirm focus:border-transparent'
const LABEL_CLASSES = 'block text-sm font-medium text-gray-700 dark:text-dark-text/80 mb-1'

export function AsignarDuenoModal({
  isOpen,
  comercioId,
  comercioNombre,
  onClose,
  onCreado,
}: AsignarDuenoModalProps) {
  const idBase = useId()
  const [nombre, setNombre] = useState('')
  const [email, setEmail] = useState('')
  const [confirmarEmail, setConfirmarEmail] = useState('')
  const [enviando, setEnviando] = useState(false)
  const [error, setError] = useState<string | null>(null)
  // La temporal vive solo en este estado en memoria: nunca se escribe en almacenamiento ni en la URL
  const [resultado, setResultado] = useState<CrearDuenoResponse | null>(null)
  const [copiado, setCopiado] = useState(false)

  const nombreLimpio = nombre.trim()
  const emailLimpio = email.trim()
  const correosDistintos = confirmarEmail.length > 0 && emailLimpio !== confirmarEmail.trim()
  const formatoInvalido = emailLimpio.length > 0 && !EMAIL_REGEX.test(emailLimpio)

  const formularioValido =
    nombreLimpio.length > 0 &&
    nombreLimpio.length <= NOMBRE_MAX &&
    emailLimpio.length > 0 &&
    emailLimpio.length <= EMAIL_MAX &&
    EMAIL_REGEX.test(emailLimpio) &&
    emailLimpio === confirmarEmail.trim()

  // Cierra el modal y descarta la temporal y los datos escritos
  const handleClose = useCallback(() => {
    setNombre('')
    setEmail('')
    setConfirmarEmail('')
    setError(null)
    setResultado(null)
    setCopiado(false)
    onClose()
  }, [onClose])

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault()
    if (!formularioValido || enviando) return
    setEnviando(true)
    setError(null)
    try {
      const respuesta = await crearDuenoComercio(comercioId, {
        nombre: nombreLimpio,
        email: emailLimpio,
      })
      setResultado(respuesta)
      onCreado()
    } catch (err) {
      // Ante un error el modal sigue abierto y conserva los datos escritos
      const code = err instanceof ApiError ? err.code : undefined
      setError((code && MENSAJES_POR_CODE[code]) || MENSAJE_GENERICO)
    } finally {
      setEnviando(false)
    }
  }

  const handleCopiar = async () => {
    if (!resultado) return
    try {
      await navigator.clipboard.writeText(resultado.tempPassword)
      setCopiado(true)
    } catch {
      setCopiado(false)
    }
  }

  return (
    <Modal isOpen={isOpen} onClose={handleClose} title="Asignar Dueño">
      {resultado ? (
        <div className="space-y-4">
          <p className="text-sm text-gray-700 dark:text-dark-text/80">
            Dueño creado para <strong>{comercioNombre}</strong>: {resultado.usuario.nombre} (
            {resultado.usuario.email}).
          </p>
          <div>
            <span className={LABEL_CLASSES}>Contraseña temporal</span>
            <div className="flex items-center gap-2">
              <code
                data-testid="temp-password"
                className="flex-1 px-3 py-2 rounded-lg bg-gray-100 dark:bg-dark-bg text-gray-900 dark:text-dark-text font-mono text-base break-all select-all"
              >
                {resultado.tempPassword}
              </code>
              <Button variant="edit" type="button" onClick={handleCopiar}>
                {copiado ? 'Copiada' : 'Copiar'}
              </Button>
            </div>
          </div>
          <p className="text-sm text-gray-700 dark:text-dark-text/80">
            Vence: <span className="font-medium">{formatDateTime(resultado.fechaExpiracion)}</span>
          </p>
          <p role="note" className="text-sm text-amber-600 dark:text-amber-400">
            Entrégala al Dueño en persona. Se muestra solo ahora y el Dueño debe cambiarla en su
            primer ingreso.
          </p>
          <div className="flex justify-end">
            <Button variant="confirm" type="button" onClick={handleClose}>
              Cerrar
            </Button>
          </div>
        </div>
      ) : (
        <form onSubmit={handleSubmit} className="space-y-4" noValidate>
          <p className="text-sm text-gray-500 dark:text-dark-text/70">
            Comercio: {comercioNombre}
          </p>
          <div>
            <label htmlFor={`${idBase}-nombre`} className={LABEL_CLASSES}>
              Nombre
            </label>
            <input
              id={`${idBase}-nombre`}
              type="text"
              value={nombre}
              maxLength={NOMBRE_MAX}
              onChange={(e) => setNombre(e.target.value)}
              disabled={enviando}
              autoComplete="off"
              className={INPUT_CLASSES}
            />
          </div>
          <div>
            <label htmlFor={`${idBase}-email`} className={LABEL_CLASSES}>
              Correo
            </label>
            <input
              id={`${idBase}-email`}
              type="email"
              value={email}
              maxLength={EMAIL_MAX}
              onChange={(e) => setEmail(e.target.value)}
              disabled={enviando}
              autoComplete="off"
              aria-invalid={formatoInvalido}
              className={INPUT_CLASSES}
            />
            {formatoInvalido && (
              <p role="alert" className="mt-1 text-sm text-red-500">
                El correo no tiene un formato válido.
              </p>
            )}
          </div>
          <div>
            <label htmlFor={`${idBase}-confirmar`} className={LABEL_CLASSES}>
              Confirmar correo
            </label>
            <input
              id={`${idBase}-confirmar`}
              type="email"
              value={confirmarEmail}
              maxLength={EMAIL_MAX}
              onChange={(e) => setConfirmarEmail(e.target.value)}
              disabled={enviando}
              autoComplete="off"
              aria-invalid={correosDistintos}
              className={INPUT_CLASSES}
            />
            {correosDistintos && (
              <p role="alert" className="mt-1 text-sm text-red-500">
                Los correos no coinciden.
              </p>
            )}
          </div>
          {error && (
            <p role="alert" className="text-sm text-red-500">
              {error}
            </p>
          )}
          <div className="flex justify-end gap-3">
            <Button variant="neutral" type="button" onClick={handleClose}>
              Cancelar
            </Button>
            <Button variant="confirm" type="submit" disabled={!formularioValido || enviando}>
              {enviando ? 'Asignando...' : 'Asignar Dueño'}
            </Button>
          </div>
        </form>
      )}
    </Modal>
  )
}
