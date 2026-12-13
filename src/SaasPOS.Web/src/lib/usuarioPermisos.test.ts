import { describe, it, expect } from 'vitest'
import { evaluar } from './usuarioPermisos'

describe('usuarioPermisos.evaluar', () => {
  it('rol sin gestión no puede nada', () => {
    expect(evaluar({ accion: 'Editar', rolActor: 'Cajero', idActor: '1', rolObjetivo: 'Cajero', idObjetivo: '2' }).permitido).toBe(false)
  })

  it('nadie se desactiva a sí mismo ni al único Dueño', () => {
    expect(evaluar({ accion: 'Desactivar', rolActor: 'Dueño', idActor: '1', rolObjetivo: 'Dueño', idObjetivo: '1' }).codigo).toBe('AUTODESACTIVACION_NO_PERMITIDA')
    expect(evaluar({ accion: 'Desactivar', rolActor: 'Dueño', idActor: '2', rolObjetivo: 'Dueño', idObjetivo: '1', objetivoEsUnicoDueno: true }).codigo).toBe('CANNOT_REMOVE_OWNER')
  })

  it('nadie cambia el rol de un Dueño ni asigna Dueño', () => {
    expect(evaluar({ accion: 'CambiarRol', rolActor: 'Dueño', idActor: '1', rolObjetivo: 'Dueño', idObjetivo: '1' }).permitido).toBe(false)
    expect(evaluar({ accion: 'CambiarRol', rolActor: 'Dueño', idActor: '1', rolObjetivo: 'Cajero', idObjetivo: '2', rolNuevo: 'Dueño' }).codigo).toBe('ASIGNAR_DUENO_NO_PERMITIDO')
  })

  it('Gerente: no gestiona Dueño, no edita otro Gerente, edita sus datos pero no su rol', () => {
    expect(evaluar({ accion: 'Editar', rolActor: 'Gerente', idActor: '1', rolObjetivo: 'Dueño', idObjetivo: '2' }).codigo).toBe('GERENTE_NO_GESTIONA_DUENO')
    expect(evaluar({ accion: 'Editar', rolActor: 'Gerente', idActor: '1', rolObjetivo: 'Gerente', idObjetivo: '2' }).codigo).toBe('GERENTE_NO_EDITA_GERENTE')
    expect(evaluar({ accion: 'Editar', rolActor: 'Gerente', idActor: '1', rolObjetivo: 'Gerente', idObjetivo: '1' }).permitido).toBe(true)
    expect(evaluar({ accion: 'CambiarRol', rolActor: 'Gerente', idActor: '1', rolObjetivo: 'Gerente', idObjetivo: '1' }).codigo).toBe('AUTOCAMBIO_ROL_NO_PERMITIDO')
  })

  it('Dueño edita a un Gerente y le cambia el rol', () => {
    expect(evaluar({ accion: 'CambiarRol', rolActor: 'Dueño', idActor: '1', rolObjetivo: 'Gerente', idObjetivo: '2', rolNuevo: 'Cajero' }).permitido).toBe(true)
  })
})
