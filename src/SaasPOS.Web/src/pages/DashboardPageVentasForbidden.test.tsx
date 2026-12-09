/**
 * Prueba de exploración de la Bug Condition (Property 1) del bugfix
 * `pos-ventas-forbidden-handling`.
 *
 * Validates: Requirements 1.1, 1.2, 2.1, 2.2
 *
 * Se espera que FALLE sobre el código sin corregir: la falla confirma que
 * `mostrarVentas` evalúa a `true` con `config === null` (fallback `?? true`) y
 * que `api.get('/api/tenants/ventas')` se dispara antes de conocer el permiso.
 *
 * Bug Condition:
 *   rol == 'Cajero' AND (config == null OR config.mostrarVentasAlCajero == false)
 */
import { render, screen, cleanup } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import * as fc from 'fast-check'

// Cliente HTTP simulado para observar las invocaciones a `api.get`.
vi.mock('../lib/api', () => ({
  api: {
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    patch: vi.fn(),
    delete: vi.fn(),
  },
}))

// Rol del usuario autenticado: siempre Cajero en esta prueba.
vi.mock('../contexts/AuthContext', () => ({
  useAuth: () => ({
    token: null,
    claims: { role: 'Cajero' },
    isAuthenticated: true,
    comercioNombre: 'Comercio Demo',
    login: vi.fn(),
    logout: vi.fn(),
    hasRole: (role: string | string[]) =>
      (Array.isArray(role) ? role : [role]).includes('Cajero'),
  }),
}))

// Configuración controlada por la prueba. `null` modela "aún no cargada".
// El prefijo `mock` permite referenciarla desde `vi.mock` (hoisted).
let mockConfig: { mostrarVentasAlCajero: boolean } | null = null

vi.mock('../hooks/useConfiguracion', () => ({
  useConfiguracion: () => ({
    config: mockConfig,
    loading: false,
    saving: false,
    error: null,
    success: false,
    // fetchConfig no hace nada: la configuración la fija la prueba.
    fetchConfig: vi.fn().mockResolvedValue(undefined),
    updateConfig: vi.fn(),
    clearSuccess: vi.fn(),
  }),
}))

import { api } from '../lib/api'
import { DashboardPage } from './DashboardPage'

const mockApiGet = vi.mocked(api.get)

const llamoAVentas = () =>
  mockApiGet.mock.calls.some(([url]) => String(url).startsWith('/api/tenants/ventas'))

function renderDashboard() {
  return render(
    <MemoryRouter>
      <DashboardPage />
    </MemoryRouter>,
  )
}

describe('DashboardPage - Cajero sin permiso de ventas (Bug Condition)', () => {
  beforeEach(() => {
    mockApiGet.mockReset()
    // Notificaciones y cualquier otra llamada responden vacío; ventas devuelve 403.
    mockApiGet.mockImplementation((url: string) => {
      if (String(url).startsWith('/api/tenants/ventas')) {
        return Promise.reject({
          status: 403,
          details: { error: 'VENTAS_VISIBILITY_RESTRICTED' },
        })
      }
      return Promise.resolve({ total: 0 })
    })
  })

  afterEach(() => {
    cleanup()
    mockConfig = null
  })

  it('con config=null no invoca GET ventas y oculta la sección de ventas', () => {
    mockConfig = null
    renderDashboard()

    // mostrarVentas debe ser false: la sección de cards no se renderiza.
    expect(screen.queryByText('Ventas del Día')).toBeNull()
    // No debe dispararse la solicitud de ventas en el render inicial.
    expect(llamoAVentas()).toBe(false)
  })

  it('propiedad: con mostrarVentasAlCajero=false no hay sección de ventas, ni GET ventas, ni error 403', async () => {
    await fc.assert(
      fc.asyncProperty(fc.constantFrom(null, { mostrarVentasAlCajero: false }), async (cfg) => {
        cleanup()
        mockApiGet.mockClear()
        mockConfig = cfg

        renderDashboard()
        // Dar tiempo a que los efectos y promesas pendientes se resuelvan.
        await new Promise((r) => setTimeout(r, 0))

        expect(screen.queryByText('Ventas del Día')).toBeNull()
        expect(screen.queryByText('Transacciones')).toBeNull()
        expect(llamoAVentas()).toBe(false)
        // Ningún mensaje de error 403 debe mostrarse.
        expect(screen.queryByText(/VENTAS_VISIBILITY_RESTRICTED|403|forbidden/i)).toBeNull()
      }),
      { numRuns: 20 },
    )
  })
})
