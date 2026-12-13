import { render, screen, waitFor, cleanup } from '@testing-library/react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { ReportesPage } from './ReportesPage'

// Mock del cliente API: la página solo debe pedir la configuración del plan.
vi.mock('../lib/api', () => ({
  api: {
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    patch: vi.fn(),
    delete: vi.fn(),
  },
}))

import { api } from '../lib/api'
const mockApiGet = vi.mocked(api.get)

/**
 * Regresión de codificación: el literal de comparación del plan debía ser 'Básico'
 * (UTF-8 correcto). Con el texto doblemente codificado, un comercio con plan Básico
 * no se reconocía y la página lanzaba las peticiones a /reportes/*.
 */
describe('ReportesPage - plan Básico', () => {
  beforeEach(() => {
    mockApiGet.mockReset()
  })

  afterEach(() => {
    cleanup()
  })

  it('muestra el aviso de reportes no disponibles y no pide /reportes/*', async () => {
    mockApiGet.mockImplementation((endpoint: string) => {
      if (endpoint === '/api/tenants/configuracion') {
        return Promise.resolve({ planNivel: 'Básico' })
      }
      return Promise.reject(new Error(`Petición inesperada: ${endpoint}`))
    })

    render(<ReportesPage />)

    expect(await screen.findByText(/no están disponibles/i)).toBeInTheDocument()

    // Ninguna petición a los reportes ni a las opciones de filtro.
    await waitFor(() => {
      const endpoints = mockApiGet.mock.calls.map(c => c[0])
      expect(endpoints).toEqual(['/api/tenants/configuracion'])
    })
  })
})

/**
 * Req 7.4 / 3.1: el Supervisor recibe 403 FORBIDDEN en GET productos. Ese fallo no
 * debe descartar los filtros de sucursales y categorías del reporte personalizado.
 */
describe('ReportesPage - Supervisor con 403 en productos', () => {
  beforeEach(() => {
    mockApiGet.mockReset()
  })

  afterEach(() => {
    cleanup()
  })

  it('carga los filtros de sucursales y categorías aunque productos devuelva 403', async () => {
    mockApiGet.mockImplementation((endpoint: string) => {
      switch (endpoint) {
        case '/api/tenants/configuracion':
          return Promise.resolve({ planNivel: 'Empresarial' })
        case '/api/tenants/sucursales':
          return Promise.resolve([{ id: 's1', nombre: 'Sucursal Norte' }])
        case '/api/tenants/categorias':
          return Promise.resolve([{ id: 'c1', nombre: 'Bebidas' }])
        case '/api/tenants/productos':
          return Promise.reject(new Error('403 FORBIDDEN'))
        default:
          // Reportes predefinidos: respuesta vacía válida.
          return Promise.resolve({ tipoReporte: '', titulo: '', datos: [], generadoEn: '' })
      }
    })

    render(<ReportesPage />)

    expect(await screen.findByRole('option', { name: 'Sucursal Norte' })).toBeInTheDocument()
    expect(await screen.findByRole('option', { name: 'Bebidas' })).toBeInTheDocument()
  })
})
