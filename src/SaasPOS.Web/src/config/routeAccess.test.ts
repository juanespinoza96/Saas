import { describe, it, expect } from 'vitest'
import fc from 'fast-check'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import {
  decideAccess,
  routeAccess,
  PUBLIC_PATHS,
  type PlanName,
} from './routeAccess'
import type { UserRole } from '../types/auth'

const NUM_RUNS = 100

const roles: UserRole[] = ['SuperAdmin', 'Dueño', 'Gerente', 'Supervisor', 'Bodeguero', 'Cajero']
const plans: (PlanName | null | undefined)[] = ['Básico', 'Intermedio', 'Empresarial', null, undefined]

const roleArb = fc.constantFrom(...roles)
const planArb = fc.constantFrom(...plans)
const entryArb = fc.constantFrom(...routeAccess)

describe('routeAccess - propiedades', () => {
  /**
   * Property 1: el acceso coincide con la matriz del registro.
   * **Validates: Requirements 3.9, 2.1, 2.3, 2.4**
   */
  it('Property 1: allow sii el rol está en allowedRoles y el plan en allowedPlans (o sin límite)', () => {
    fc.assert(
      fc.property(entryArb, roleArb, planArb, (entry, role, plan) => {
        const rolOk = entry.allowedRoles.includes(role)
        const planOk = !entry.allowedPlans || (!!plan && entry.allowedPlans.includes(plan))
        const esperado = rolOk && planOk ? 'allow' : 'redirect-dashboard'
        expect(decideAccess(entry.path, { role, plan })).toBe(esperado)
      }),
      { numRuns: NUM_RUNS },
    )
  })

  /**
   * Property 2: una ruta fuera del registro con sesión redirige al dashboard.
   * **Validates: Requirements 2.8, 2.6**
   */
  it('Property 2: ruta fuera del registro con sesión => redirect-dashboard', () => {
    const conocidas = new Set<string>([...routeAccess.map((e) => e.path), ...PUBLIC_PATHS, '/'])
    const pathArb = fc
      .array(fc.stringMatching(/^[a-z0-9-]{1,10}$/), { minLength: 1, maxLength: 3 })
      .map((segs) => '/' + segs.join('/'))
      .filter((p) => !conocidas.has(p))
    fc.assert(
      fc.property(pathArb, roleArb, planArb, (path, role, plan) => {
        expect(decideAccess(path, { role, plan })).toBe('redirect-dashboard')
      }),
      { numRuns: NUM_RUNS },
    )
  })

  /**
   * Property 4: barra final o query no cambian la decisión.
   * **Validates: Requirements 2.7, 3.8**
   */
  it('Property 4: barra final o query string no cambia la decisión', () => {
    const sufijoArb = fc.constantFrom('', '/', '//', '?a=1', '/?x=y', '?q=%20z', '#frag')
    fc.assert(
      fc.property(entryArb, roleArb, planArb, sufijoArb, (entry, role, plan, sufijo) => {
        const sesion = { role, plan }
        expect(decideAccess(entry.path + sufijo, sesion)).toBe(decideAccess(entry.path, sesion))
      }),
      { numRuns: NUM_RUNS },
    )
  })

  /**
   * Property 10: sin sesión, rutas no públicas => login; públicas => allow.
   * **Validates: Requirements 1.3, 12.1**
   */
  it('Property 10: sin sesión redirige a login salvo rutas públicas', () => {
    const noPublicas = fc.oneof(
      entryArb.map((e) => e.path),
      fc.stringMatching(/^[a-z0-9-]{1,10}$/).map((s) => '/x-' + s),
    )
    fc.assert(
      fc.property(noPublicas, (path) => {
        expect(decideAccess(path, null)).toBe('redirect-login')
      }),
      { numRuns: NUM_RUNS },
    )
    fc.assert(
      fc.property(fc.constantFrom(...PUBLIC_PATHS), fc.constantFrom('', '/'), (path, sufijo) => {
        expect(decideAccess(path + sufijo, null)).toBe('allow')
      }),
      { numRuns: NUM_RUNS },
    )
  })
})

describe('routeAccess - cobertura del router', () => {
  it('cada ruta declarada en router/routes.tsx tiene entrada en el registro', () => {
    const fuente = readFileSync(resolve(__dirname, '../router/routes.tsx'), 'utf-8')
    const declaradas = [...fuente.matchAll(/path="([^"]+)"/g)]
      .map((m) => m[1] ?? '')
      .filter((p) => p !== '*' && p !== '/' && !(PUBLIC_PATHS as readonly string[]).includes(p))
    expect(declaradas.length).toBeGreaterThan(0)
    const registradas = new Set(routeAccess.map((e) => e.path))
    const faltantes = declaradas.filter((p) => !registradas.has(p))
    expect(faltantes).toEqual([])
  })
})
