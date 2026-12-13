import { render, screen, cleanup, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { UsuariosPage } from './UsuariosPage'

// Actor mutable: cada prueba define quién es el usuario autenticado.
const actor = { role: 'Dueño', sub: 'd1' }

vi.mock('../contexts/AuthContext', () => ({
  useAuth: () => ({
    isAuthenticated: true,
    token: null,
    claims: { role: actor.role, sub: actor.sub },
    comercioNombre: 'Comercio Demo',
    hasRole: (roles: string | string[]) => {
      const lista = Array.isArray(roles) ? roles : [roles]
      return lista.includes(actor.role)
    },
  }),
}))

vi.mock('../lib/api', () => ({
  api: { get: vi.fn(), post: vi.fn(), put: vi.fn(), patch: vi.fn(), delete: vi.fn() },
}))

// Roles disponibles fijos para que el selector de rol se renderice como <select>.
vi.mock('../hooks/useRolesDisponibles', () => ({
  useRolesDisponibles: () => ({
    roles: [
      { id: 'Gerente', nombre: 'Gerente' },
      { id: 'Cajero', nombre: 'Cajero' },
    ],
    isLoading: false,
    error: null,
  }),
}))

import { api } from '../lib/api'
const mockApiGet = vi.mocked(api.get)

interface U {
  id: string
  nombre: string
  email: string
  rol: string
  activo: boolean
  sucursalId: number | null
}

function u(id: string, nombre: string, rol: string, activo = true): U {
  return { id, nombre, email: `${id}@demo.com`, rol, activo, sucursalId: null }
}

function mockGets(usuarios: U[]) {
  mockApiGet.mockImplementation((endpoint: string) => {
    if (endpoint === '/api/tenants/usuarios') return Promise.resolve(usuarios)
    if (endpoint === '/api/tenants/usuarios/limite') {
      return Promise.resolve({ limiteUsuarios: null, usuariosActuales: usuarios.length, puedeAgregar: true })
    }
    return Promise.resolve([])
  })
}

async function fila(nombre: string): Promise<HTMLElement> {
  return (await screen.findByText(nombre)).closest('tr') as HTMLElement
}

function boton(f: HTMLElement, nombre: string) {
  return within(f).queryByRole('button', { name: nombre })
}

describe('UsuariosPage — acciones según UsuarioPermisosPolicy (tarea 10.2)', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })
  afterEach(() => {
    cleanup()
  })

  it('Dueño: no puede desactivarse a sí mismo (único Dueño) pero sí editar y gestionar a otros', async () => {
    actor.role = 'Dueño'
    actor.sub = 'd1'
    mockGets([
      u('d1', 'Dueño Uno', 'Dueño'),
      u('g1', 'Gerente Uno', 'Gerente'),
      u('c1', 'Cajero Uno', 'Cajero'),
      u('c2', 'Cajero Dos', 'Cajero', false),
    ])
    render(<UsuariosPage />)

    const fDueno = await fila('Dueño Uno')
    expect(boton(fDueno, 'Editar')).toBeInTheDocument()
    expect(boton(fDueno, 'Desactivar')).not.toBeInTheDocument()

    const fGerente = await fila('Gerente Uno')
    expect(boton(fGerente, 'Editar')).toBeInTheDocument()
    expect(boton(fGerente, 'Desactivar')).toBeInTheDocument()

    const fInactivo = await fila('Cajero Dos')
    expect(boton(fInactivo, 'Activar')).toBeInTheDocument()
    expect(boton(fInactivo, 'Desactivar')).not.toBeInTheDocument()
  })

  it('Dueño con un segundo Dueño activo: puede desactivar al otro, nunca a sí mismo', async () => {
    actor.role = 'Dueño'
    actor.sub = 'd1'
    mockGets([u('d1', 'Dueño Uno', 'Dueño'), u('d2', 'Dueño Dos', 'Dueño')])
    render(<UsuariosPage />)

    expect(boton(await fila('Dueño Dos'), 'Desactivar')).toBeInTheDocument()
    expect(boton(await fila('Dueño Uno'), 'Desactivar')).not.toBeInTheDocument()
  })

  it('Gerente: no ve acciones sobre un Dueño, no edita a otro Gerente ni se desactiva a sí mismo', async () => {
    actor.role = 'Gerente'
    actor.sub = 'g1'
    mockGets([
      u('d1', 'Dueño Uno', 'Dueño'),
      u('g1', 'Gerente Uno', 'Gerente'),
      u('g2', 'Gerente Dos', 'Gerente'),
      u('c1', 'Cajero Uno', 'Cajero'),
    ])
    render(<UsuariosPage />)

    const fDueno = await fila('Dueño Uno')
    expect(boton(fDueno, 'Editar')).not.toBeInTheDocument()
    expect(boton(fDueno, 'Desactivar')).not.toBeInTheDocument()
    expect(boton(fDueno, 'Activar')).not.toBeInTheDocument()

    const fSelf = await fila('Gerente Uno')
    expect(boton(fSelf, 'Editar')).toBeInTheDocument()
    expect(boton(fSelf, 'Desactivar')).not.toBeInTheDocument()

    const fOtroGerente = await fila('Gerente Dos')
    expect(boton(fOtroGerente, 'Editar')).not.toBeInTheDocument()

    const fCajero = await fila('Cajero Uno')
    expect(boton(fCajero, 'Editar')).toBeInTheDocument()
    expect(boton(fCajero, 'Desactivar')).toBeInTheDocument()
  })

  it('selector de rol: Dueño lo habilita para un Cajero y lo deshabilita para el Dueño', async () => {
    actor.role = 'Dueño'
    actor.sub = 'd1'
    mockGets([u('d1', 'Dueño Uno', 'Dueño'), u('c1', 'Cajero Uno', 'Cajero')])
    const user = userEvent.setup()
    render(<UsuariosPage />)

    await user.click(boton(await fila('Cajero Uno'), 'Editar')!)
    expect(await screen.findByRole('combobox', { name: 'Seleccionar rol' })).toBeEnabled()
    await user.click(screen.getByRole('button', { name: 'Cancelar' }))

    await user.click(boton(await fila('Dueño Uno'), 'Editar')!)
    expect(await screen.findByRole('combobox', { name: 'Seleccionar rol' })).toBeDisabled()
  })

  it('selector de rol: Gerente lo deshabilita para sí mismo y lo habilita para un Cajero', async () => {
    actor.role = 'Gerente'
    actor.sub = 'g1'
    mockGets([u('g1', 'Gerente Uno', 'Gerente'), u('c1', 'Cajero Uno', 'Cajero')])
    const user = userEvent.setup()
    render(<UsuariosPage />)

    await user.click(boton(await fila('Gerente Uno'), 'Editar')!)
    expect(await screen.findByRole('combobox', { name: 'Seleccionar rol' })).toBeDisabled()
    await user.click(screen.getByRole('button', { name: 'Cancelar' }))

    await user.click(boton(await fila('Cajero Uno'), 'Editar')!)
    expect(await screen.findByRole('combobox', { name: 'Seleccionar rol' })).toBeEnabled()
  })
})
