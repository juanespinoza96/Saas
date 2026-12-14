/**
 * Pruebas de la visibilidad del botón "Asignar Dueño" en el detalle del comercio.
 * Validates: Requirements 6.1, 6.2, 6.8, 6.14, 8.9
 */
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { ComercioDetallePage } from './ComercioDetallePage'

const apiMock = vi.hoisted(() => vi.fn())
const crearMock = vi.hoisted(() => vi.fn())

vi.mock('../lib/api', async (importOriginal) => {
  const original = await importOriginal<typeof import('../lib/api')>()
  return { ...original, apiRequest: apiMock, crearDuenoComercio: crearMock }
})

const COMERCIO = {
  id: 5,
  ruc: '1790000000001',
  razonSocial: 'Tienda Uno',
  planNombre: 'Básico',
  planId: 1,
  estado: 'Activo',
  fechaRegistro: '2026-01-01T00:00:00Z',
  fechaProximoCorte: '2026-02-03T00:00:00Z',
  usaFacturacionSRI: false,
  activo: true,
}

const DUENO = { id: 7, nombre: 'Ana', email: 'ana@tienda.com', rol: 'Dueño', activo: true }
const CAJERO = { id: 8, nombre: 'Luis', email: 'luis@tienda.com', rol: 'Cajero', activo: true }

/** Configura las respuestas de la API; `usuarios` puede ser una función para variar entre llamadas. */
function configurarApi(usuarios: () => unknown[] | Error) {
  apiMock.mockImplementation(async (endpoint: string) => {
    if (endpoint.endsWith('/usuarios')) {
      const r = usuarios()
      if (r instanceof Error) throw r
      return r
    }
    if (endpoint === '/api/admin/comercios/5') return COMERCIO
    if (endpoint.endsWith('/pagos')) return []
    if (endpoint === '/api/admin/planes') return []
    if (endpoint.endsWith('/cobro')) throw new Error('sin cobro')
    return []
  })
}

function renderPagina() {
  return render(
    <MemoryRouter initialEntries={['/comercios/5']}>
      <Routes>
        <Route path="/comercios/:id" element={<ComercioDetallePage />} />
      </Routes>
    </MemoryRouter>,
  )
}

describe('ComercioDetallePage - Asignar Dueño', () => {
  beforeEach(() => {
    apiMock.mockReset()
    crearMock.mockReset()
    vi.spyOn(console, 'error').mockImplementation(() => {})
  })

  it('muestra el botón y el aviso cuando no hay Dueño activo', async () => {
    configurarApi(() => [CAJERO])
    renderPagina()
    expect(await screen.findByRole('button', { name: 'Asignar Dueño' })).toBeInTheDocument()
    expect(screen.getByText('Sin Dueño asignado')).toBeInTheDocument()
  })

  it('muestra el botón si el único Dueño está inactivo', async () => {
    configurarApi(() => [{ ...DUENO, activo: false }])
    renderPagina()
    expect(await screen.findByRole('button', { name: 'Asignar Dueño' })).toBeInTheDocument()
  })

  it('oculta el botón y el aviso cuando hay un Dueño activo', async () => {
    configurarApi(() => [DUENO])
    renderPagina()
    await screen.findByText('Tienda Uno')
    expect(screen.queryByRole('button', { name: 'Asignar Dueño' })).not.toBeInTheDocument()
    expect(screen.queryByText('Sin Dueño asignado')).not.toBeInTheDocument()
  })

  it('oculta el botón y el aviso si falló la carga de usuarios', async () => {
    configurarApi(() => new Error('fallo'))
    renderPagina()
    await screen.findByText('Tienda Uno')
    expect(screen.queryByRole('button', { name: 'Asignar Dueño' })).not.toBeInTheDocument()
    expect(screen.queryByText('Sin Dueño asignado')).not.toBeInTheDocument()
  })

  it('recarga los usuarios tras el alta, oculta el botón y conserva la temporal visible', async () => {
    const user = userEvent.setup()
    let creado = false
    configurarApi(() => (creado ? [DUENO] : []))
    crearMock.mockImplementation(async () => {
      creado = true
      return {
        usuario: DUENO,
        solicitudId: 1,
        tempPassword: 'Tmp#Secreta12',
        fechaExpiracion: '2030-01-02T10:00:00Z',
      }
    })
    renderPagina()
    await user.click(await screen.findByRole('button', { name: 'Asignar Dueño' }))

    await user.type(screen.getByLabelText('Nombre'), 'Ana')
    await user.type(screen.getByLabelText('Correo'), 'ana@tienda.com')
    await user.type(screen.getByLabelText('Confirmar correo'), 'ana@tienda.com')
    // Dentro del modal el botón de envío es el último con ese nombre
    const botones = screen.getAllByRole('button', { name: 'Asignar Dueño' })
    await user.click(botones[botones.length - 1]!)

    // La temporal sigue visible tras la recarga silenciosa
    expect(await screen.findByTestId('temp-password')).toHaveTextContent('Tmp#Secreta12')
    // La página recargó los usuarios y ya no hay botón ni aviso
    await vi.waitFor(() => {
      expect(screen.queryByText('Sin Dueño asignado')).not.toBeInTheDocument()
      expect(screen.queryByRole('button', { name: 'Asignar Dueño' })).not.toBeInTheDocument()
    })
  })
})
