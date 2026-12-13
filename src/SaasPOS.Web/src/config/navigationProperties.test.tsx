/**
 * Pruebas de propiedad (fast-check) del menú y del enlace Chat IA.
 *
 * Property 3: Menú y guard coherentes.
 * Property 9: Visibilidad del enlace Chat IA.
 *
 * **Validates: Requirements 1.2, 4.1, 4.2**
 */
import { describe, it, expect, vi, afterEach } from 'vitest'
import * as fc from 'fast-check'
import { render, cleanup } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { getMenuItemsFor } from './navigation'
import { decideAccess, routeAccess, type AccessSession, type PlanName } from './routeAccess'
import type { UserRole } from '../types/auth'
import { createTestAuthValue, testJwtClaims } from '../test/renderWithAuth'

// Estado mutable del mock de useAuth, compartido con la fábrica de vi.mock.
const estado = vi.hoisted(() => ({
  valor: null as unknown,
}))

vi.mock('../contexts/AuthContext', () => ({
  useAuth: () => estado.valor,
}))

// Se importa después del mock para que Header use el useAuth de prueba.
import { Header } from '../components/layout/Header'

const ROLES: UserRole[] = ['SuperAdmin', 'Dueño', 'Gerente', 'Supervisor', 'Cajero', 'Bodeguero']
const PLANES: Array<PlanName | null | undefined | string> = [
  'Básico',
  'Intermedio',
  'Empresarial',
  null,
  undefined,
  'Desconocido', // plan fuera del catálogo
]

const arbSesion = fc.record({
  role: fc.constantFrom(...ROLES),
  plan: fc.constantFrom(...PLANES),
}) as fc.Arbitrary<AccessSession>

const NUM_RUNS = 100

afterEach(() => cleanup())

describe('Property 3: Menú y guard coherentes', () => {
  it('una ruta está en el menú si y solo si decideAccess permite y la entrada tiene menu', () => {
    fc.assert(
      fc.property(arbSesion, (sesion) => {
        const enMenu = new Set(getMenuItemsFor(sesion).map((i) => i.path))
        for (const entrada of routeAccess) {
          const esperado =
            decideAccess(entrada.path, sesion) === 'allow' && entrada.menu !== null
          expect(enMenu.has(entrada.path)).toBe(esperado)
        }
      }),
      { numRuns: NUM_RUNS },
    )
  })

  it('sin sesión no hay menú', () => {
    expect(getMenuItemsFor(null)).toEqual([])
  })
})

describe('Property 9: Visibilidad del enlace Chat IA', () => {
  it('lógica pura: allow si y solo si rol Dueño/Gerente y plan Empresarial', () => {
    fc.assert(
      fc.property(arbSesion, (sesion) => {
        const esperado =
          (sesion.role === 'Dueño' || sesion.role === 'Gerente') && sesion.plan === 'Empresarial'
        expect(decideAccess('/chat-ia', sesion) === 'allow').toBe(esperado)
      }),
      { numRuns: NUM_RUNS },
    )
  })

  it('componente Header: muestra "Chat IA" si y solo si decideAccess permite', () => {
    fc.assert(
      fc.property(arbSesion, (sesion) => {
        estado.valor = {
          ...createTestAuthValue({
            claims: { ...testJwtClaims, role: sesion.role },
            isAuthenticated: true,
          }),
          plan: sesion.plan ?? null,
          planStatus: 'ready',
        }
        const { queryByText, unmount } = render(
          <MemoryRouter>
            <Header />
          </MemoryRouter>,
        )
        const visible = queryByText('Chat IA') !== null
        unmount()
        const esperado =
          (sesion.role === 'Dueño' || sesion.role === 'Gerente') && sesion.plan === 'Empresarial'
        expect(visible).toBe(esperado)
        expect(visible).toBe(decideAccess('/chat-ia', sesion) === 'allow')
      }),
      { numRuns: NUM_RUNS },
    )
  })
})
