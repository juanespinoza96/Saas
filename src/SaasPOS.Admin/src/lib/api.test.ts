/**
 * Pruebas del cliente de API del panel Admin (`apiRequest` / `ApiError`).
 * Validates: Requirements 6.13, 8.13
 */
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { apiRequest, ApiError, setOnUnauthorized, clearApiCache } from './api'

/** Construye una respuesta de error simulada; `json` puede rechazar para simular cuerpo vacío o no JSON. */
function respuestaError(status: number, statusText: string, json: () => Promise<unknown>) {
  return { ok: false, status, statusText, json } as unknown as Response
}

/** Ejecuta una petición que debe fallar y devuelve el error capturado. */
async function capturarError(): Promise<ApiError> {
  try {
    // Se usa POST para evitar el cache y la deduplicación de GET
    await apiRequest('/api/admin/prueba', { method: 'POST', body: { a: 1 } })
  } catch (e) {
    return e as ApiError
  }
  throw new Error('Se esperaba que apiRequest lanzara un error')
}

describe('apiRequest - errores', () => {
  let fetchMock: ReturnType<typeof vi.fn>
  let onUnauthorized: ReturnType<typeof vi.fn>

  beforeEach(() => {
    fetchMock = vi.fn()
    vi.stubGlobal('fetch', fetchMock)
    onUnauthorized = vi.fn()
    setOnUnauthorized(onUnauthorized)
    clearApiCache()
    localStorage.clear()
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
    clearApiCache()
    localStorage.clear()
  })

  it('lanza ApiError con mensaje, status y code del cuerpo', async () => {
    fetchMock.mockResolvedValue(
      respuestaError(409, 'Conflict', async () => ({ error: 'Ya existe', code: 'OWNER_ALREADY_EXISTS' })),
    )

    const error = await capturarError()

    expect(error).toBeInstanceOf(ApiError)
    expect(error.message).toBe('API Error: 409 Conflict')
    expect(error.status).toBe(409)
    expect(error.code).toBe('OWNER_ALREADY_EXISTS')
    expect(onUnauthorized).not.toHaveBeenCalled()
  })

  it('tolera un cuerpo vacío o no JSON: code queda undefined', async () => {
    fetchMock.mockResolvedValue(
      respuestaError(500, 'Internal Server Error', () => Promise.reject(new SyntaxError('Unexpected end of JSON input'))),
    )

    const error = await capturarError()

    expect(error).toBeInstanceOf(ApiError)
    expect(error.message).toBe('API Error: 500 Internal Server Error')
    expect(error.status).toBe(500)
    expect(error.code).toBeUndefined()
  })

  it('ignora un code que no es texto', async () => {
    fetchMock.mockResolvedValue(respuestaError(400, 'Bad Request', async () => ({ code: 123 })))

    const error = await capturarError()

    expect(error.status).toBe(400)
    expect(error.code).toBeUndefined()
  })

  it('ante un 401 invoca onUnauthorized y lanza ApiError', async () => {
    fetchMock.mockResolvedValue(
      respuestaError(401, 'Unauthorized', async () => ({ code: 'TOKEN_REVOCADO' })),
    )

    const error = await capturarError()

    expect(onUnauthorized).toHaveBeenCalledTimes(1)
    expect(error.message).toBe('API Error: 401 Unauthorized')
    expect(error.status).toBe(401)
    expect(error.code).toBe('TOKEN_REVOCADO')
  })

  it('un 401 con cuerpo no JSON también invoca onUnauthorized', async () => {
    fetchMock.mockResolvedValue(
      respuestaError(401, 'Unauthorized', () => Promise.reject(new SyntaxError('no JSON'))),
    )

    const error = await capturarError()

    expect(onUnauthorized).toHaveBeenCalledTimes(1)
    expect(error.status).toBe(401)
    expect(error.code).toBeUndefined()
  })
})
