/**
 * Preservación (spec tsc-errores-ticket-print-bug-condition, tarea 2).
 *
 * Fija el comportamiento en tiempo de ejecución del helper `declaraciones` del caso 5
 * de TicketPrintBugCondition.test.tsx, mediante una copia local del helper original
 * (con `?? ''` / `?? null` para compilar bajo noUncheckedIndexedAccess sin cambiar
 * el resultado). Debe seguir pasando tras la corrección de la tarea 3.
 *
 * **Validates: Requirements 3.1, 3.2, 3.3**
 */
import { describe, it, expect } from 'vitest'
import fc from 'fast-check'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'

const printCss = readFileSync(resolve(__dirname, '../styles/print.css'), 'utf-8')

// Copia del helper original: devuelve las declaraciones de la primera regla cuyo
// selector (normalizado) coincide, o null si ninguna coincide.
function declaraciones(cuerpo: string, selectorRegex: RegExp): string | null {
  const re = /([^{}]+)\{([^{}]*)\}/g
  let m: RegExpExecArray | null
  while ((m = re.exec(cuerpo)) !== null) {
    const selector = (m[1] ?? '').replace(/\/\*[\s\S]*?\*\//g, '').replace(/\s+/g, ' ').trim()
    if (selectorRegex.test(selector)) return m[2] ?? null
  }
  return null
}

// Extrae el cuerpo del bloque @media print, igual que el caso 5
function cuerpoMediaPrint(css: string): string {
  const sinComentarios = css.replace(/\/\*[\s\S]*?\*\//g, '')
  const bloque = /@media\s+print\s*\{([\s\S]*)\}\s*$/.exec(sinComentarios.trim())
  return bloque?.[1] ?? ''
}

describe('Preservación: helper declaraciones sobre print.css real', () => {
  const cuerpo = cuerpoMediaPrint(printCss)

  it('devuelve declaraciones no nulas para los selectores del ticket', () => {
    expect(declaraciones(cuerpo, /^body \*$/)).not.toBeNull()
    expect(declaraciones(cuerpo, /^#ticket-print-root, #ticket-print-root \*$/)).not.toBeNull()
    expect(declaraciones(cuerpo, /^#ticket-print-root$/)).not.toBeNull()
  })

  it('devuelve null para un selector inexistente', () => {
    expect(declaraciones(cuerpo, /^\.no-existe$/)).toBeNull()
  })
})

describe('Preservación: helper declaraciones con CSS generado', () => {
  // Selectores simples y distintos entre sí
  const selectorArb = fc
    .uniqueArray(fc.stringMatching(/^[a-z][a-z0-9-]{0,7}$/), { minLength: 1, maxLength: 6 })
    .map((ids) => ids.map((id) => `.${id}`))
  // Declaraciones: vacías o con propiedades simples (sin llaves)
  const cuerpoReglaArb = fc.oneof(
    fc.constant(''),
    fc.constant('   '),
    fc.stringMatching(/^[a-z]{1,8}: ?[a-z0-9]{1,8};$/),
  )

  it('devuelve el cuerpo exacto ("" incluido) de la regla cuyo selector coincide', () => {
    fc.assert(
      fc.property(
        selectorArb,
        fc.array(cuerpoReglaArb, { minLength: 6, maxLength: 6 }),
        fc.nat(5),
        (selectores, cuerpos, idx) => {
          const reglas = selectores.map((s, i) => ({ s, c: cuerpos[i] ?? '' }))
          const css = reglas.map((r) => `  ${r.s} {${r.c}}`).join('\n')
          const objetivo = reglas[idx % reglas.length]
          expect(objetivo).toBeDefined()
          const esperado = objetivo?.c ?? null
          const escapado = (objetivo?.s ?? '').replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
          expect(declaraciones(css, new RegExp(`^${escapado}$`))).toBe(esperado)
        },
      ),
      { numRuns: 100 },
    )
  })

  it('devuelve null cuando ningún selector coincide', () => {
    fc.assert(
      fc.property(selectorArb, fc.array(cuerpoReglaArb, { minLength: 6, maxLength: 6 }), (selectores, cuerpos) => {
        const css = selectores.map((s, i) => `${s} {${cuerpos[i] ?? ''}}`).join('\n')
        expect(declaraciones(css, /^#inexistente$/)).toBeNull()
      }),
      { numRuns: 100 },
    )
  })

  it('con selectores repetidos devuelve la primera regla que coincide', () => {
    fc.assert(
      fc.property(cuerpoReglaArb, cuerpoReglaArb, (a, b) => {
        const css = `.x {${a}}\n.x {${b}}`
        expect(declaraciones(css, /^\.x$/)).toBe(a)
      }),
      { numRuns: 100 },
    )
  })

  it('normaliza espacios y comentarios del selector antes de comparar', () => {
    fc.assert(
      fc.property(cuerpoReglaArb, (c) => {
        const css = `/* c */  .a ,\n   .b   {${c}}`
        expect(declaraciones(css, /^\.a , \.b$/)).toBe(c)
      }),
      { numRuns: 100 },
    )
  })
})
