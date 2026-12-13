import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen } from '@testing-library/react'
import { MemoryRouter, Routes, Route } from 'react-router-dom'
import { RoleRouteGuard } from './RoleRouteGuard'
import type { UserRole } from '../types/auth'

// Estado simulado del AuthContext para cada prueba.
const authState = vi.hoisted(() => ({
  value: {} as Record<string, unknown>,
}))

vi.mock('../contexts/AuthContext', () => ({
  useAuth: () => authState.value,
}))

function setAuth(opts: {
  role?: UserRole
  plan?: string | null
  planStatus?: 'loading' | 'ready' | 'unknown'
  authenticated?: boolean
}) {
  const authenticated = opts.authenticated ?? true
  authState.value = {
    isAuthenticated: authenticated,
    claims: authenticated ? { role: opts.role ?? 'Dueño' } : null,
    plan: opts.plan ?? null,
    planStatus: opts.planStatus ?? 'ready',
  }
}

function renderEn(ruta: string) {
  return render(
    <MemoryRouter initialEntries={[ruta]}>
      <Routes>
        <Route element={<RoleRouteGuard />}>
          <Route path="/productos" element={<div>pagina-productos</div>} />
          <Route path="/reportes" element={<div>pagina-reportes</div>} />
          <Route path="/no-registrada" element={<div>pagina-no-registrada</div>} />
        </Route>
        <Route path="/dashboard" element={<div>pagina-dashboard</div>} />
        <Route path="/login" element={<div>pagina-login</div>} />
      </Routes>
    </MemoryRouter>,
  )
}

describe('RoleRouteGuard', () => {
  beforeEach(() => {
    setAuth({})
  })

  it('redirige a /dashboard sin mensaje cuando el rol no está permitido', () => {
    setAuth({ role: 'Cajero' })
    renderEn('/productos')
    expect(screen.getByText('pagina-dashboard')).toBeInTheDocument()
    expect(screen.queryByText('pagina-productos')).not.toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('renderiza la ruta cuando el rol está permitido', () => {
    setAuth({ role: 'Gerente' })
    renderEn('/productos')
    expect(screen.getByText('pagina-productos')).toBeInTheDocument()
  })

  it('deniega una ruta desconocida (fuera del registro)', () => {
    setAuth({ role: 'Dueño' })
    renderEn('/no-registrada')
    expect(screen.getByText('pagina-dashboard')).toBeInTheDocument()
    expect(screen.queryByText('pagina-no-registrada')).not.toBeInTheDocument()
  })

  it('sin sesión redirige a /login', () => {
    setAuth({ authenticated: false })
    renderEn('/productos')
    expect(screen.getByText('pagina-login')).toBeInTheDocument()
  })

  it('muestra estado de carga si planStatus es loading y la ruta limita planes', () => {
    setAuth({ role: 'Dueño', plan: null, planStatus: 'loading' })
    renderEn('/reportes')
    expect(screen.getByRole('status')).toBeInTheDocument()
    expect(screen.queryByText('pagina-dashboard')).not.toBeInTheDocument()
    expect(screen.queryByText('pagina-reportes')).not.toBeInTheDocument()
  })
})
