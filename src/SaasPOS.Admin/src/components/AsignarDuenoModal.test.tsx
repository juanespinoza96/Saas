/**
 * Pruebas del modal de alta del Dueño.
 * Validates: Requirements 6.3, 6.4, 6.5, 6.6, 6.7, 6.9, 6.10, 6.11, 8.8
 */
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { AsignarDuenoModal } from './AsignarDuenoModal'
import { ApiError } from '../lib/api'
import type { CrearDuenoResponse } from '../types/dueno'

const crearMock = vi.hoisted(() => vi.fn())

// Se reemplaza solo crearDuenoComercio; ApiError se conserva real
vi.mock('../lib/api', async (importOriginal) => {
  const original = await importOriginal<typeof import('../lib/api')>()
  return { ...original, crearDuenoComercio: crearMock }
})

const RESPUESTA: CrearDuenoResponse = {
  usuario: { id: 7, nombre: 'Ana Pérez', email: 'ana@tienda.com', rol: 'Dueño', activo: true },
  solicitudId: 3,
  tempPassword: 'Tmp#Secreta12',
  fechaExpiracion: '2030-01-02T10:00:00Z',
}

function renderModal(props: Partial<React.ComponentProps<typeof AsignarDuenoModal>> = {}) {
  const onClose = vi.fn()
  const onCreado = vi.fn()
  const utils = render(
    <AsignarDuenoModal
      isOpen
      comercioId={5}
      comercioNombre="Tienda Uno"
      onClose={onClose}
      onCreado={onCreado}
      {...props}
    />,
  )
  return { onClose, onCreado, ...utils }
}

async function llenar(user: ReturnType<typeof userEvent.setup>, confirmar = 'ana@tienda.com') {
  await user.type(screen.getByLabelText('Nombre'), 'Ana Pérez')
  await user.type(screen.getByLabelText('Correo'), 'ana@tienda.com')
  await user.type(screen.getByLabelText('Confirmar correo'), confirmar)
}

const botonEnviar = () => screen.getByRole('button', { name: 'Asignar Dueño' })

describe('AsignarDuenoModal', () => {
  beforeEach(() => {
    crearMock.mockReset()
    localStorage.clear()
    sessionStorage.clear()
  })

  it('deshabilita el envío con campos vacíos, correos distintos o formato inválido', async () => {
    const user = userEvent.setup()
    renderModal()
    expect(botonEnviar()).toBeDisabled()

    await llenar(user, 'otra@tienda.com')
    expect(botonEnviar()).toBeDisabled()
    expect(screen.getByText('Los correos no coinciden.')).toBeInTheDocument()

    await user.clear(screen.getByLabelText('Correo'))
    await user.clear(screen.getByLabelText('Confirmar correo'))
    await user.type(screen.getByLabelText('Correo'), 'sin-arroba')
    await user.type(screen.getByLabelText('Confirmar correo'), 'sin-arroba')
    expect(botonEnviar()).toBeDisabled()
    expect(screen.getByText('El correo no tiene un formato válido.')).toBeInTheDocument()
  })

  it('habilita el envío con datos válidos y lo deshabilita mientras la llamada está en curso', async () => {
    const user = userEvent.setup()
    let resolver!: (r: CrearDuenoResponse) => void
    crearMock.mockReturnValue(new Promise<CrearDuenoResponse>((res) => (resolver = res)))
    renderModal()
    await llenar(user)
    expect(botonEnviar()).toBeEnabled()

    await user.click(botonEnviar())
    expect(crearMock).toHaveBeenCalledWith(5, { nombre: 'Ana Pérez', email: 'ana@tienda.com' })
    expect(screen.getByRole('button', { name: 'Asignando...' })).toBeDisabled()

    resolver(RESPUESTA)
    await screen.findByTestId('temp-password')
  })

  it('muestra la temporal en monoespaciada con copiar, expiración y aviso, y notifica onCreado', async () => {
    const user = userEvent.setup()
    crearMock.mockResolvedValue(RESPUESTA)
    const writeText = vi.fn().mockResolvedValue(undefined)
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true })
    const { onCreado } = renderModal()
    await llenar(user)
    await user.click(botonEnviar())

    const temporal = await screen.findByTestId('temp-password')
    expect(temporal).toHaveTextContent('Tmp#Secreta12')
    expect(temporal.className).toContain('font-mono')
    expect(screen.getByText(/Vence:/)).toBeInTheDocument()
    expect(screen.getByText(/primer ingreso/)).toBeInTheDocument()
    expect(onCreado).toHaveBeenCalledTimes(1)

    await user.click(screen.getByRole('button', { name: 'Copiar' }))
    expect(writeText).toHaveBeenCalledWith('Tmp#Secreta12')

    // La temporal no se escribe en almacenamiento ni en la URL
    expect(localStorage.length).toBe(0)
    expect(sessionStorage.length).toBe(0)
    expect(window.location.href).not.toContain('Tmp#Secreta12')
  })

  it.each([
    ['OWNER_ALREADY_EXISTS', 'Este comercio ya tiene un Dueño activo.'],
    ['EMAIL_ALREADY_EXISTS', 'Ese correo ya está registrado en otro usuario.'],
    ['COMERCIO_NOT_FOUND', 'El comercio no existe.'],
    ['DATOS_INVALIDOS', 'Los datos ingresados no son válidos. Revisa el nombre y el correo.'],
    ['OTRO_CODIGO', 'No se pudo asignar el Dueño. Intenta de nuevo.'],
  ])('muestra el mensaje para el code %s y conserva los datos', async (code, mensaje) => {
    const user = userEvent.setup()
    crearMock.mockRejectedValue(new ApiError(409, 'Conflict', code))
    renderModal()
    await llenar(user)
    await user.click(botonEnviar())

    expect(await screen.findByText(mensaje)).toBeInTheDocument()
    expect(screen.getByLabelText('Nombre')).toHaveValue('Ana Pérez')
    expect(screen.getByLabelText('Correo')).toHaveValue('ana@tienda.com')
    expect(screen.getByLabelText('Confirmar correo')).toHaveValue('ana@tienda.com')
    expect(botonEnviar()).toBeEnabled()
  })

  it('usa el mensaje genérico ante un error que no es ApiError', async () => {
    const user = userEvent.setup()
    crearMock.mockRejectedValue(new Error('red caída'))
    renderModal()
    await llenar(user)
    await user.click(botonEnviar())
    expect(
      await screen.findByText('No se pudo asignar el Dueño. Intenta de nuevo.'),
    ).toBeInTheDocument()
  })

  it('descarta la temporal al cerrar y no la muestra al reabrir', async () => {
    const user = userEvent.setup()
    crearMock.mockResolvedValue(RESPUESTA)
    const { onClose } = renderModal()
    await llenar(user)
    await user.click(botonEnviar())
    await screen.findByTestId('temp-password')

    await user.click(screen.getByRole('button', { name: 'Cerrar' }))
    expect(onClose).toHaveBeenCalledTimes(1)
    // El estado se reinició: vuelve el formulario vacío y no queda la temporal
    await waitFor(() => expect(screen.queryByTestId('temp-password')).not.toBeInTheDocument())
    expect(screen.getByLabelText('Nombre')).toHaveValue('')
    expect(screen.queryByText('Tmp#Secreta12')).not.toBeInTheDocument()
  })
})
