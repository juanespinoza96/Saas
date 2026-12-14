import { useState, useEffect, useCallback } from 'react'
import { useParams, useNavigate } from 'react-router-dom'
import { apiRequest } from '../lib/api'
import { formatDateTime } from '../lib/dateUtils'
import { Button } from '../components/ui/Button'
import { Modal } from '../components/ui/Modal'
import { ConfirmDialog } from '../components/ui/ConfirmDialog'
import { RecuperacionDuenosModal } from '../components/RecuperacionDuenosModal'
import { AsignarDuenoModal } from '../components/AsignarDuenoModal'
import { LicenciaFields } from '../components/ui/LicenciaFields'
import { buildLicencia } from '../lib/licencia'
import { METODOS_PAGO, METODO_PAGO_POR_DEFECTO } from '../lib/metodosPago'
import type { ResumenCobroDto, TipoPago } from '../types/cobro'

/** Formatea una fecha DateOnly (YYYY-MM-DD) sin desfase de zona horaria */
function formatFechaSolo(fecha: string): string {
  const [y, m, d] = fecha.split('-')
  return `${d}/${m}/${y}`
}

interface Comercio {
  id: number
  ruc: string
  razonSocial: string
  planNombre: string
  planId: number
  estado: string
  fechaRegistro: string
  fechaProximoCorte: string
  usaFacturacionSRI: boolean
  activo: boolean
}

interface Usuario {
  id: number
  nombre: string
  email: string
  rol: string
  activo: boolean
}

interface Pago {
  id: number
  montoPagado: number
  fechaPago: string
  metodoPago: string
  referencia: string
  /** Tipo de pago: Mensualidad o Licencia (pago único) */
  tipo: TipoPago
}

interface Plan {
  id: number
  nombre: string
}

type TabKey = 'info' | 'usuarios' | 'pagos'

export function ComercioDetallePage() {
  const { id } = useParams<{ id: string }>()
  const navigate = useNavigate()

  const [comercio, setComercio] = useState<Comercio | null>(null)
  const [usuarios, setUsuarios] = useState<Usuario[]>([])
  const [pagos, setPagos] = useState<Pago[]>([])
  const [planes, setPlanes] = useState<Plan[]>([])
  // Resumen de cobro que alimenta el panel "Cobro"
  const [cobro, setCobro] = useState<ResumenCobroDto | null>(null)
  // Registro de la licencia pendiente (modal del panel Cobro)
  const [showLicencia, setShowLicencia] = useState(false)
  const [licenciaMetodo, setLicenciaMetodo] = useState<string>(METODO_PAGO_POR_DEFECTO)
  const [licenciaReferencia, setLicenciaReferencia] = useState('')
  const [licenciaError, setLicenciaError] = useState<string | null>(null)
  // Secciones cuya carga falló (la pantalla sigue visible con el resto)
  const [seccionesFallidas, setSeccionesFallidas] = useState<string[]>([])
  const [loading, setLoading] = useState(true)
  const [activeTab, setActiveTab] = useState<TabKey>('info')

  // Estados de las acciones
  const [confirmSuspend, setConfirmSuspend] = useState(false)
  const [confirmReactivate, setConfirmReactivate] = useState(false)
  const [showChangePlan, setShowChangePlan] = useState(false)
  const [showRegisterPayment, setShowRegisterPayment] = useState(false)
  const [showRecuperacion, setShowRecuperacion] = useState(false)
  const [showAsignarDueno, setShowAsignarDueno] = useState(false)
  const [actionLoading, setActionLoading] = useState(false)

  // Formulario de cambio de plan
  const [selectedPlanId, setSelectedPlanId] = useState<number>(0)

  // Formulario de registro de pago
  const [paymentMonto, setPaymentMonto] = useState('')
  const [paymentMetodo, setPaymentMetodo] = useState('')
  const [paymentReferencia, setPaymentReferencia] = useState('')

  // Con `silencioso` no se muestra el esqueleto de carga, para no desmontar modales abiertos
  const fetchData = useCallback(async (silencioso = false) => {
    if (!id) return
    if (!silencioso) setLoading(true)
    try {
      // allSettled: el fallo de una llamada no impide cargar el resto de la pantalla
      const [comercioRes, usuariosRes, pagosRes, planesRes, cobroRes] = await Promise.allSettled([
        apiRequest<Comercio>(`/api/admin/comercios/${id}`),
        apiRequest<Usuario[]>(`/api/admin/comercios/${id}/usuarios`),
        apiRequest<Pago[]>(`/api/admin/comercios/${id}/pagos`),
        apiRequest<Plan[]>('/api/admin/planes'),
        apiRequest<ResumenCobroDto>(`/api/admin/comercios/${id}/cobro`),
      ])

      const fallidas: string[] = []

      // El comercio es imprescindible: sin él se muestra el mensaje de error de la pantalla
      if (comercioRes.status === 'fulfilled') {
        setComercio(comercioRes.value)
        setSelectedPlanId(comercioRes.value.planId)
      } else {
        console.error('Error loading commerce detail:', comercioRes.reason)
        setComercio(null)
      }

      // Las demás secciones degradan a valores vacíos si su llamada falla
      if (usuariosRes.status === 'fulfilled') {
        setUsuarios(usuariosRes.value)
      } else {
        console.error('Error loading users:', usuariosRes.reason)
        setUsuarios([])
        fallidas.push('usuarios')
      }
      if (pagosRes.status === 'fulfilled') {
        setPagos(pagosRes.value)
      } else {
        console.error('Error loading payments:', pagosRes.reason)
        setPagos([])
        fallidas.push('pagos')
      }
      if (planesRes.status === 'fulfilled') {
        setPlanes(planesRes.value)
      } else {
        console.error('Error loading plans:', planesRes.reason)
        setPlanes([])
        fallidas.push('planes')
      }
      if (cobroRes.status === 'fulfilled') {
        setCobro(cobroRes.value)
      } else {
        console.error('Error loading billing summary:', cobroRes.reason)
        setCobro(null)
        fallidas.push('cobro')
      }
      setSeccionesFallidas(fallidas)
    } finally {
      setLoading(false)
    }
  }, [id])

  useEffect(() => {
    fetchData()
  }, [fetchData])

  // Hay Dueño activo si algún usuario tiene rol Dueño y está activo
  const tieneDueno = usuarios.some((u) => u.rol === 'Dueño' && u.activo)
  // No se declara "Sin Dueño" si la lista de usuarios no cargó
  const mostrarAsignarDueno =
    !loading && !seccionesFallidas.includes('usuarios') && !tieneDueno

  const handleSuspend = async () => {
    setActionLoading(true)
    try {
      await apiRequest(`/api/admin/comercios/${id}/suspender`, { method: 'PATCH' })
      await fetchData()
    } catch (error) {
      console.error('Error suspending commerce:', error)
    } finally {
      setActionLoading(false)
      setConfirmSuspend(false)
    }
  }

  const handleReactivate = async () => {
    setActionLoading(true)
    try {
      await apiRequest(`/api/admin/comercios/${id}/reactivar`, { method: 'PATCH' })
      await fetchData()
    } catch (error) {
      console.error('Error reactivating commerce:', error)
    } finally {
      setActionLoading(false)
      setConfirmReactivate(false)
    }
  }

  const handleChangePlan = async () => {
    setActionLoading(true)
    try {
      await apiRequest(`/api/admin/comercios/${id}/plan`, {
        method: 'PATCH',
        body: { planId: selectedPlanId },
      })
      await fetchData()
    } catch (error) {
      console.error('Error changing plan:', error)
    } finally {
      setActionLoading(false)
      setShowChangePlan(false)
    }
  }

  const handleRegisterPayment = async (e: React.FormEvent) => {
    e.preventDefault()
    setActionLoading(true)
    try {
      await apiRequest(`/api/admin/comercios/${id}/pagos`, {
        method: 'POST',
        body: {
          montoPagado: parseFloat(paymentMonto),
          metodoPago: paymentMetodo,
          referencia: paymentReferencia,
        },
      })
      setPaymentMonto('')
      setPaymentMetodo('')
      setPaymentReferencia('')
      setShowRegisterPayment(false)
      await fetchData()
    } catch (error) {
      console.error('Error registering payment:', error)
    } finally {
      setActionLoading(false)
    }
  }

  const abrirLicencia = () => {
    setLicenciaMetodo(METODO_PAGO_POR_DEFECTO)
    setLicenciaReferencia('')
    setLicenciaError(null)
    setShowLicencia(true)
  }

  // Registra la licencia pendiente; el monto lo fija el backend (Plan.Precio vigente)
  const handleRegistrarLicencia = async (e: React.FormEvent) => {
    e.preventDefault()
    setActionLoading(true)
    setLicenciaError(null)
    try {
      await apiRequest(`/api/admin/comercios/${id}/licencia`, {
        method: 'POST',
        body: buildLicencia(true, licenciaMetodo, licenciaReferencia),
      })
      setShowLicencia(false)
      await fetchData()
    } catch (error) {
      console.error('Error registering license:', error)
      const mensaje = error instanceof Error ? error.message : ''
      if (mensaje.includes('409')) {
        // LICENCIA_YA_PAGADA: otro registro se adelantó; se refresca el resumen
        setLicenciaError('La licencia de este comercio ya fue pagada.')
        await fetchData()
      } else {
        setLicenciaError('No se pudo registrar la licencia. Intente nuevamente.')
      }
    } finally {
      setActionLoading(false)
    }
  }

  if (loading) {
    return (
      <div className="space-y-6">
        <div className="animate-pulse space-y-4">
          <div className="h-8 bg-gray-200 dark:bg-dark-surface rounded w-1/3"></div>
          <div className="h-4 bg-gray-200 dark:bg-dark-surface rounded w-1/2"></div>
          <div className="h-64 bg-gray-200 dark:bg-dark-surface rounded"></div>
        </div>
      </div>
    )
  }

  if (!comercio) {
    return (
      <div className="space-y-6">
        <p className="text-red-500">No se pudo cargar la información del comercio.</p>
        <Button variant="neutral" onClick={() => navigate('/comercios')}>
          ← Volver a Comercios
        </Button>
      </div>
    )
  }

  const tabs: { key: TabKey; label: string }[] = [
    { key: 'info', label: 'Info General' },
    { key: 'usuarios', label: `Usuarios (${usuarios.length})` },
    { key: 'pagos', label: `Pagos (${pagos.length})` },
  ]

  return (
    <div className="space-y-6">
      {/* Botón de volver */}
      <button
        onClick={() => navigate('/comercios')}
        className="text-sm text-gray-500 dark:text-dark-text/60 hover:text-gray-700 dark:hover:text-dark-text flex items-center gap-1"
      >
        ← Volver a Comercios
      </button>

      {/* Aviso de carga parcial: alguna llamada falló pero el resto se muestra */}
      {seccionesFallidas.length > 0 && (
        <p role="alert" className="text-sm text-amber-600 dark:text-amber-400">
          No se pudo cargar: {seccionesFallidas.join(', ')}. Recargue la página para reintentar.
        </p>
      )}

      {/* Encabezado */}
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-4">
        <div>
          <h2 className="text-2xl font-bold text-gray-900 dark:text-dark-text">
            {comercio.razonSocial}
          </h2>
          <p className="text-gray-500 dark:text-dark-text/70 text-sm mt-1">
            RUC: {comercio.ruc} · Plan: {comercio.planNombre}
          </p>
        </div>
        <span
          className={`inline-flex px-3 py-1 rounded-full text-xs font-semibold w-fit ${
            comercio.activo
              ? 'bg-green-100 text-green-800 dark:bg-green-900/30 dark:text-green-400'
              : 'bg-red-100 text-red-800 dark:bg-red-900/30 dark:text-red-400'
          }`}
        >
          {comercio.estado}
        </span>
      </div>

      {/* Acciones rápidas */}
      <div className="flex flex-wrap gap-3">
        {comercio.activo ? (
          <Button variant="danger" onClick={() => setConfirmSuspend(true)}>
            Suspender
          </Button>
        ) : (
          <Button variant="confirm" onClick={() => setConfirmReactivate(true)}>
            Reactivar
          </Button>
        )}
        <Button variant="edit" onClick={() => setShowChangePlan(true)}>
          Cambiar Plan
        </Button>
        <Button variant="confirm" onClick={() => setShowRegisterPayment(true)}>
          Registrar Pago
        </Button>
        {/* Abre el modal cross-tenant de recuperación de contraseña de dueños (Req 13.1) */}
        <Button variant="edit" onClick={() => setShowRecuperacion(true)}>
          Recuperación de contraseña (Dueños)
        </Button>
        {/* Alta del Dueño: solo si el comercio no tiene Dueño activo y la lista de usuarios cargó */}
        {mostrarAsignarDueno && (
          <Button variant="confirm" onClick={() => setShowAsignarDueno(true)}>
            Asignar Dueño
          </Button>
        )}
      </div>

      {mostrarAsignarDueno && (
        <p role="status" className="text-sm text-amber-600 dark:text-amber-400">
          Sin Dueño asignado
        </p>
      )}

      {/* Panel Cobro: plan, licencia, suspensión, cuota y próximo corte */}
      {cobro && (
        <section
          aria-label="Cobro"
          className="bg-white dark:bg-dark-surface rounded-xl p-6 shadow-sm border border-gray-100 dark:border-dark-surface space-y-4"
        >
          <div className="flex items-center justify-between gap-3">
            <h3 className="text-lg font-semibold text-gray-900 dark:text-dark-text">Cobro</h3>
            {!cobro.licenciaPagada && (
              <Button variant="confirm" onClick={abrirLicencia}>
                Registrar licencia
              </Button>
            )}
          </div>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <InfoRow
              label="Plan vigente"
              value={`${cobro.planNombre} · Mensualidad $${cobro.cuotaMensual.toFixed(2)}`}
            />
            <InfoRow
              label="Licencia"
              value={
                cobro.licenciaPagada
                  ? `Pagada · $${cobro.licenciaMonto.toFixed(2)}${
                      cobro.licenciaFechaPago ? ` · ${formatFechaSolo(cobro.licenciaFechaPago)}` : ''
                    }`
                  : `Pendiente · $${cobro.licenciaMonto.toFixed(2)}`
              }
            />
            <InfoRow label="Estado del comercio" value={cobro.comercioEstado} />
            <InfoRow label="Motivo de suspensión" value={cobro.motivoSuspension ?? '—'} />
            <InfoRow
              label="Cuota"
              value={
                cobro.cuotaEstado === null
                  ? 'Sin suscripción'
                  : `${cobro.cuotaEstado}${
                      cobro.cuotaMonto !== null ? ` · $${cobro.cuotaMonto.toFixed(2)}` : ''
                    }${cobro.cuotaEsProporcional ? ' (proporcional)' : ''}`
              }
            />
            <InfoRow
              label="Próximo corte"
              value={cobro.proximoCorte ? formatFechaSolo(cobro.proximoCorte) : '—'}
            />
          </div>
        </section>
      )}

      {/* Pestañas */}
      <div className="border-b border-gray-200 dark:border-dark-surface">
        <nav className="flex gap-4">
          {tabs.map((tab) => (
            <button
              key={tab.key}
              onClick={() => setActiveTab(tab.key)}
              className={`pb-3 px-1 text-sm font-medium border-b-2 transition-colors ${
                activeTab === tab.key
                  ? 'border-action-confirm text-action-confirm'
                  : 'border-transparent text-gray-500 dark:text-dark-text/60 hover:text-gray-700 dark:hover:text-dark-text'
              }`}
            >
              {tab.label}
            </button>
          ))}
        </nav>
      </div>

      {/* Contenido de la pestaña */}
      <div className="bg-white dark:bg-dark-surface rounded-xl p-6 shadow-sm border border-gray-100 dark:border-dark-surface">
        {activeTab === 'info' && (
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <InfoRow label="Fecha de Registro" value={formatDateTime(comercio.fechaRegistro)} />
            <InfoRow label="Próximo Corte" value={formatDateTime(comercio.fechaProximoCorte)} />
            <InfoRow label="Facturación SRI" value={comercio.usaFacturacionSRI ? 'Sí' : 'No'} />
            <InfoRow label="Plan Actual" value={comercio.planNombre} />
            <InfoRow label="Estado" value={comercio.estado} />
            <InfoRow label="RUC" value={comercio.ruc} />
          </div>
        )}

        {activeTab === 'usuarios' && (
          <div className="overflow-x-auto">
            {usuarios.length === 0 ? (
              <p className="text-gray-400 dark:text-dark-text/50 text-center py-4">
                No hay usuarios registrados.
              </p>
            ) : (
              <table className="w-full text-sm">
                <thead>
                  <tr className="text-left text-gray-500 dark:text-dark-text/60 border-b border-gray-100 dark:border-dark-surface/50">
                    <th className="pb-3 font-medium">Nombre</th>
                    <th className="pb-3 font-medium">Email</th>
                    <th className="pb-3 font-medium">Rol</th>
                    <th className="pb-3 font-medium">Estado</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-gray-50 dark:divide-dark-surface/50">
                  {usuarios.map((u) => (
                    <tr key={u.id} className="text-gray-700 dark:text-dark-text">
                      <td className="py-3">{u.nombre}</td>
                      <td className="py-3">{u.email}</td>
                      <td className="py-3">{u.rol}</td>
                      <td className="py-3">
                        <span
                          className={`inline-flex px-2 py-0.5 rounded text-xs font-medium ${
                            u.activo
                              ? 'bg-green-100 text-green-700 dark:bg-green-900/30 dark:text-green-400'
                              : 'bg-gray-100 text-gray-600 dark:bg-gray-700 dark:text-gray-400'
                          }`}
                        >
                          {u.activo ? 'Activo' : 'Inactivo'}
                        </span>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </div>
        )}

        {activeTab === 'pagos' && (
          <div className="overflow-x-auto">
            {pagos.length === 0 ? (
              <p className="text-gray-400 dark:text-dark-text/50 text-center py-4">
                No hay pagos registrados.
              </p>
            ) : (
              <table className="w-full text-sm">
                <thead>
                  <tr className="text-left text-gray-500 dark:text-dark-text/60 border-b border-gray-100 dark:border-dark-surface/50">
                    <th className="pb-3 font-medium">Fecha</th>
                    <th className="pb-3 font-medium">Tipo</th>
                    <th className="pb-3 font-medium">Monto</th>
                    <th className="pb-3 font-medium">Método</th>
                    <th className="pb-3 font-medium">Referencia</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-gray-50 dark:divide-dark-surface/50">
                  {pagos.map((p) => (
                    <tr key={p.id} className="text-gray-700 dark:text-dark-text">
                      <td className="py-3">{formatDateTime(p.fechaPago)}</td>
                      <td className="py-3">
                        {/* Etiqueta del tipo de pago: Licencia (pago único) o Mensualidad */}
                        <span
                          className={`inline-block px-2 py-0.5 rounded-full text-xs font-medium ${
                            p.tipo === 'Licencia'
                              ? 'bg-purple-100 text-purple-700 dark:bg-purple-900/30 dark:text-purple-300'
                              : 'bg-blue-100 text-blue-700 dark:bg-blue-900/30 dark:text-blue-300'
                          }`}
                        >
                          {p.tipo}
                        </span>
                      </td>
                      <td className="py-3 font-medium">${p.montoPagado.toFixed(2)}</td>
                      <td className="py-3">{p.metodoPago}</td>
                      <td className="py-3 text-gray-500 dark:text-dark-text/60">{p.referencia}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </div>
        )}
      </div>

      {/* Diálogo de confirmación de suspensión */}
      <ConfirmDialog
        isOpen={confirmSuspend}
        onClose={() => setConfirmSuspend(false)}
        onConfirm={handleSuspend}
        title="Suspender Comercio"
        message={`¿Está seguro de suspender "${comercio.razonSocial}"? El comercio perderá acceso al sistema hasta que sea reactivado.`}
        confirmLabel="Suspender"
        variant="danger"
        loading={actionLoading}
      />

      {/* Diálogo de confirmación de reactivación */}
      <ConfirmDialog
        isOpen={confirmReactivate}
        onClose={() => setConfirmReactivate(false)}
        onConfirm={handleReactivate}
        title="Reactivar Comercio"
        message={`¿Está seguro de reactivar "${comercio.razonSocial}"?`}
        confirmLabel="Reactivar"
        variant="confirm"
        loading={actionLoading}
      />

      {/* Modal de cambio de plan */}
      <Modal isOpen={showChangePlan} onClose={() => setShowChangePlan(false)} title="Cambiar Plan">
        <div className="space-y-4">
          <div>
            <label className="block text-sm font-medium text-gray-700 dark:text-dark-text/80 mb-1">
              Nuevo Plan
            </label>
            <select
              value={selectedPlanId}
              onChange={(e) => setSelectedPlanId(Number(e.target.value))}
              className="w-full px-3 py-2 rounded-lg border border-gray-300 dark:border-dark-surface dark:bg-dark-bg dark:text-dark-text focus:ring-2 focus:ring-action-confirm focus:border-transparent"
            >
              {planes.map((plan) => (
                <option key={plan.id} value={plan.id}>
                  {plan.nombre}
                </option>
              ))}
            </select>
          </div>
          <div className="flex justify-end gap-3">
            <Button variant="neutral" onClick={() => setShowChangePlan(false)}>
              Cancelar
            </Button>
            <Button
              variant="edit"
              onClick={handleChangePlan}
              disabled={actionLoading || selectedPlanId === comercio.planId}
            >
              {actionLoading ? 'Guardando...' : 'Cambiar Plan'}
            </Button>
          </div>
        </div>
      </Modal>

      {/* Modal de registro de pago */}
      <Modal
        isOpen={showRegisterPayment}
        onClose={() => setShowRegisterPayment(false)}
        title="Registrar Pago"
      >
        <form onSubmit={handleRegisterPayment} className="space-y-4">
          <div>
            <label className="block text-sm font-medium text-gray-700 dark:text-dark-text/80 mb-1">
              Monto ($)
            </label>
            <input
              type="number"
              step="0.01"
              min="0.01"
              value={paymentMonto}
              onChange={(e) => setPaymentMonto(e.target.value)}
              required
              className="w-full px-3 py-2 rounded-lg border border-gray-300 dark:border-dark-surface dark:bg-dark-bg dark:text-dark-text focus:ring-2 focus:ring-action-confirm focus:border-transparent"
              placeholder="0.00"
            />
          </div>
          <div>
            <label className="block text-sm font-medium text-gray-700 dark:text-dark-text/80 mb-1">
              Método de Pago
            </label>
            <select
              value={paymentMetodo}
              onChange={(e) => setPaymentMetodo(e.target.value)}
              required
              className="w-full px-3 py-2 rounded-lg border border-gray-300 dark:border-dark-surface dark:bg-dark-bg dark:text-dark-text focus:ring-2 focus:ring-action-confirm focus:border-transparent"
            >
              <option value="">Seleccionar...</option>
              {METODOS_PAGO.map((m) => (
                <option key={m} value={m}>{m}</option>
              ))}
            </select>
          </div>
          <div>
            <label className="block text-sm font-medium text-gray-700 dark:text-dark-text/80 mb-1">
              Referencia
            </label>
            <input
              type="text"
              value={paymentReferencia}
              onChange={(e) => setPaymentReferencia(e.target.value)}
              required
              className="w-full px-3 py-2 rounded-lg border border-gray-300 dark:border-dark-surface dark:bg-dark-bg dark:text-dark-text focus:ring-2 focus:ring-action-confirm focus:border-transparent"
              placeholder="Nro. de comprobante"
            />
          </div>
          <div className="flex justify-end gap-3">
            <Button variant="neutral" type="button" onClick={() => setShowRegisterPayment(false)}>
              Cancelar
            </Button>
            <Button variant="confirm" type="submit" disabled={actionLoading}>
              {actionLoading ? 'Registrando...' : 'Registrar Pago'}
            </Button>
          </div>
        </form>
      </Modal>

      {/* Modal de registro de la licencia pendiente (pago único) */}
      <Modal
        isOpen={showLicencia}
        onClose={() => setShowLicencia(false)}
        title="Registrar Licencia"
      >
        <form onSubmit={handleRegistrarLicencia} className="space-y-4">
          <LicenciaFields
            registrar
            onRegistrarChange={() => {}}
            metodoPago={licenciaMetodo}
            onMetodoPagoChange={setLicenciaMetodo}
            referencia={licenciaReferencia}
            onReferenciaChange={setLicenciaReferencia}
            montoLicencia={cobro?.licenciaMonto}
            disabled={actionLoading}
          />
          {licenciaError && (
            <p role="alert" className="text-sm text-red-500">
              {licenciaError}
            </p>
          )}
          <div className="flex justify-end gap-3">
            <Button variant="neutral" type="button" onClick={() => setShowLicencia(false)}>
              Cancelar
            </Button>
            <Button variant="confirm" type="submit" disabled={actionLoading}>
              {actionLoading ? 'Registrando...' : 'Registrar Licencia'}
            </Button>
          </div>
        </form>
      </Modal>

      {/* Modal de alta del Dueño; tras el éxito se recarga sin mostrar el esqueleto para conservar la temporal */}
      <AsignarDuenoModal
        isOpen={showAsignarDueno}
        comercioId={comercio.id}
        comercioNombre={comercio.razonSocial}
        onClose={() => setShowAsignarDueno(false)}
        onCreado={() => {
          void fetchData(true)
        }}
      />

      {/* Modal de recuperación de contraseña de dueños (cross-tenant) */}
      <RecuperacionDuenosModal
        isOpen={showRecuperacion}
        onClose={() => setShowRecuperacion(false)}
      />
    </div>
  )
}

function InfoRow({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex flex-col">
      <span className="text-xs text-gray-500 dark:text-dark-text/60 uppercase tracking-wide">
        {label}
      </span>
      <span className="text-gray-900 dark:text-dark-text font-medium mt-1">{value}</span>
    </div>
  )
}


