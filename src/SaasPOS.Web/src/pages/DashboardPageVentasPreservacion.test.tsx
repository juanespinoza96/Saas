/**
 * Pruebas de preservación (Property 2) del bugfix `pos-ventas-forbidden-handling`.
 *
 * Validates: Requirements 3.1, 3.2, 3.3, 3.4
 *
 * Fijan el comportamiento que NO debe cambiar con la corrección:
 *  (a) Gerente/Supervisor/Dueño ven la sección de ventas y se invoca GET ventas.
 *  (b) Cajero con mostrarVentasAlCajero=true ve la sección de ventas.
 *  (c) Errores no-403 (500) del endpoint de ventas no se tratan como "sin permiso".
 *  (d) En PosBarPage, buscar/vender funcionan con independencia del flag.
 */
import { render, screen, cleanup, waitFor, act, fireEvent } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import * as fc from 'fast-check'

// Cliente HTTP simulado para observar las invocaciones.
vi.mock('../lib/api', () => ({
  api: {
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    patch: vi.fn(),
    delete: vi.fn(),
  },
}))

// Rol y configuración controlados por la prueba (el prefijo `mock` permite
// referenciarlos desde `vi.mock`, que se eleva al inicio del archivo).
let mockRole = 'Gerente'
let mockConfig: { mostrarVentasAlCajero: boolean } | null = null

vi.mock('../contexts/AuthContext', () => ({
  useAuth: () => ({
    token: null,
    claims: { role: mockRole },
    isAuthenticated: true,
    comercioNombre: 'Comercio Demo',
    login: vi.fn(),
    logout: vi.fn(),
    hasRole: (role: string | string[]) =>
      (Array.isArray(role) ? role : [role]).includes(mockRole),
  }),
}))

vi.mock('../hooks/useConfiguracion', () => ({
  useConfiguracion: () => ({
    config: mockConfig,
    loading: false,
    saving: false,
    error: null,
    success: false,
    fetchConfig: vi.fn().mockResolvedValue(undefined),
    updateConfig: vi.fn(),
    clearSuccess: vi.fn(),
  }),
}))

import { api } from '../lib/api'
import { DashboardPage } from './DashboardPage'
import { PosBarPage } from './PosBarPage'

const mockApiGet = vi.mocked(api.get)
const mockApiPost = vi.mocked(api.post)

const llamadasAVentas = () =>
  mockApiGet.mock.calls.filter(([url]) => String(url).startsWith('/api/tenants/ventas'))

function renderDashboard() {
  return render(
    <MemoryRouter>
      <DashboardPage />
    </MemoryRouter>,
  )
}

/** Respuesta por defecto: ventas con dos registros, el resto vacío. */
function mockRespuestasOk() {
  mockApiGet.mockImplementation((url: string) => {
    if (String(url).startsWith('/api/tenants/ventas')) {
      return Promise.resolve([
        { id: 1, total: 10, fechaVenta: '2025-01-01' },
        { id: 2, total: 20, fechaVenta: '2025-01-01' },
      ]) as never
    }
    return Promise.resolve({ total: 0 }) as never
  })
}

describe('DashboardPage - preservación de la visibilidad de ventas', () => {
  beforeEach(() => {
    mockApiGet.mockReset()
    mockRespuestasOk()
  })

  afterEach(() => {
    cleanup()
    mockConfig = null
    mockRole = 'Gerente'
  })

  it('(a) propiedad: Gerente/Supervisor/Dueño ven ventas y se llama a GET ventas', async () => {
    await fc.assert(
      fc.asyncProperty(
        fc.constantFrom('Gerente', 'Supervisor', 'Dueño'),
        fc.boolean(),
        async (rol, flag) => {
          cleanup()
          mockApiGet.mockClear()
          mockRole = rol
          // El flag de Cajero no debe afectar a los roles con permiso.
          mockConfig = { mostrarVentasAlCajero: flag }

          renderDashboard()

          expect(screen.getByText('Ventas del Día')).toBeInTheDocument()
          expect(screen.getByText('Transacciones')).toBeInTheDocument()
          await waitFor(() => expect(llamadasAVentas().length).toBeGreaterThan(0))
        },
      ),
      { numRuns: 20 },
    )
  })

  it('(a) los totales de ventas se muestran con los datos recibidos', async () => {
    mockRole = 'Dueño'
    mockConfig = { mostrarVentasAlCajero: false }
    renderDashboard()

    await waitFor(() => expect(screen.getByText('$30.00')).toBeInTheDocument())
    expect(screen.getByText('2')).toBeInTheDocument()
    expect(screen.getByText('$15.00')).toBeInTheDocument()
  })

  it('(b) Cajero con mostrarVentasAlCajero=true ve la sección y se llama a GET ventas', async () => {
    mockRole = 'Cajero'
    mockConfig = { mostrarVentasAlCajero: true }
    renderDashboard()

    expect(screen.getByText('Ventas del Día')).toBeInTheDocument()
    await waitFor(() => expect(llamadasAVentas().length).toBeGreaterThan(0))
  })

  it('(c) un 500 en ventas no se trata como "sin permiso": la sección se mantiene y no hay fallo no controlado', async () => {
    mockRole = 'Gerente'
    mockConfig = { mostrarVentasAlCajero: false }
    mockApiGet.mockImplementation((url: string) => {
      if (String(url).startsWith('/api/tenants/ventas')) {
        return Promise.reject({ status: 500, message: 'Error interno del servidor' }) as never
      }
      return Promise.resolve({ total: 0 }) as never
    })

    renderDashboard()

    await waitFor(() => expect(llamadasAVentas().length).toBeGreaterThan(0))
    // Se espera a que la promesa rechazada se procese sin propagar la excepción.
    await act(async () => {
      await new Promise((r) => setTimeout(r, 0))
    })
    expect(screen.getByText('Ventas del Día')).toBeInTheDocument()
    // El 500 no se convierte en un mensaje de visibilidad restringida.
    expect(screen.queryByText(/VENTAS_VISIBILITY_RESTRICTED/)).toBeNull()
  })
})

describe('PosBarPage - preservación de operaciones independientes del flag', () => {
  const productos = [
    { id: 1, nombre: 'Empanada', tipoArticulo: 'Venta Directa', precioLista: 1.5, categoriaId: 1, categoriaNombre: 'Snacks' },
    { id: 2, nombre: 'Jugo de Naranja', tipoArticulo: 'Venta Directa', precioLista: 2.0, categoriaId: 2, categoriaNombre: 'Bebidas' },
  ]

  beforeEach(() => {
    mockApiGet.mockReset()
    mockApiPost.mockReset()
    mockApiPost.mockResolvedValue(undefined as never)
    mockApiGet.mockImplementation((url: string) => {
      const u = String(url)
      if (u.includes('productos')) return Promise.resolve(productos) as never
      if (u.includes('configuracion')) return Promise.resolve({ esBarEscolar: true }) as never
      if (u.includes('sucursales')) return Promise.resolve([{ id: 1, nombre: 'Principal' }]) as never
      return Promise.resolve([]) as never
    })
  })

  afterEach(() => {
    cleanup()
    mockConfig = null
    mockRole = 'Gerente'
  })

  it('(d) propiedad: buscar productos y vender funcionan con cualquier rol y valor del flag', async () => {
    await fc.assert(
      fc.asyncProperty(
        fc.constantFrom('Cajero', 'Gerente', 'Dueño'),
        fc.constantFrom(null, { mostrarVentasAlCajero: false }, { mostrarVentasAlCajero: true }),
        async (rol, cfg) => {
          cleanup()
          mockApiPost.mockClear()
          mockRole = rol
          mockConfig = cfg

          render(<PosBarPage />)

          await waitFor(() => expect(screen.getByText('Empanada')).toBeInTheDocument())

          // Búsqueda: filtra el listado de productos.
          fireEvent.change(screen.getByLabelText('Buscar producto'), { target: { value: 'jugo' } })
          expect(screen.queryByText('Empanada')).toBeNull()
          expect(screen.getByText('Jugo de Naranja')).toBeInTheDocument()

          // Venta: un clic registra la venta en el endpoint de bar escolar.
          await act(async () => {
            screen.getByLabelText(/Vender Jugo de Naranja/i).click()
          })
          await waitFor(() =>
            expect(mockApiPost).toHaveBeenCalledWith('/api/tenants/ventas/bar-escolar', {
              sucursalId: 1,
              productoId: 2,
            }),
          )
          await waitFor(() => expect(screen.getByText(/✓ Jugo de Naranja/)).toBeInTheDocument())
        },
      ),
      { numRuns: 9 },
    )
  })

  it('(c) un fallo 500 al cargar datos iniciales sigue mostrando el mensaje de error', async () => {
    mockRole = 'Gerente'
    mockApiGet.mockImplementation(() => Promise.reject({ status: 500, message: 'Error interno' }) as never)

    render(<PosBarPage />)

    await waitFor(() =>
      expect(screen.getByText('Error al cargar datos iniciales.')).toBeInTheDocument(),
    )
  })
})
