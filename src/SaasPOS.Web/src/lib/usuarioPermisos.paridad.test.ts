import { describe, it, expect } from 'vitest'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { evaluar, type AccionUsuario } from './usuarioPermisos'

/**
 * Prueba de paridad: evalúa la réplica del frontend con la misma tabla de casos que usa
 * la prueba del backend (UsuarioPermisosParidadTests). Si una copia de la política cambia
 * sin la otra, una de las dos suites falla.
 */
interface Caso {
  nombre: string
  accion: AccionUsuario
  rolActor: string
  idActor: number
  rolObjetivo: string
  idObjetivo: number
  rolNuevo: string | null
  objetivoEsUnicoDueno: boolean
  permitido: boolean
  codigo: string | null
}

// Vitest se ejecuta desde src/SaasPOS.Web (en jsdom, import.meta.url no es una URL de archivo)
const rutaCasos = resolve(process.cwd(), '../SaasPOS.Tests/Fixtures/usuario-permisos-casos.json')
const casos: Caso[] = JSON.parse(readFileSync(rutaCasos, 'utf-8'))

describe('usuarioPermisos.evaluar: paridad con el backend', () => {
  it('la tabla compartida no está vacía', () => {
    expect(casos.length).toBeGreaterThan(0)
  })

  it.each(casos)('$nombre', (c) => {
    const d = evaluar({
      accion: c.accion,
      rolActor: c.rolActor,
      idActor: String(c.idActor),
      rolObjetivo: c.rolObjetivo,
      idObjetivo: String(c.idObjetivo),
      rolNuevo: c.rolNuevo,
      objetivoEsUnicoDueno: c.objetivoEsUnicoDueno,
    })

    expect(d.permitido).toBe(c.permitido)
    expect(d.codigo ?? null).toBe(c.codigo)
  })
})
