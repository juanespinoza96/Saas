import { Navigate, Outlet, useLocation } from 'react-router-dom'
import { useAuth } from '../contexts/AuthContext'
import { decideAccess, normalizePath, routeAccess } from '../config/routeAccess'

/**
 * Guard de rutas por rol y plan (deny-by-default).
 *
 * Layout route que envuelve a `AppLayout` y aplica `decideAccess` con la ruta
 * actual y la sesión (rol y plan del AuthContext):
 * - `allow`: renderiza `<Outlet />`.
 * - `redirect-dashboard`: redirige a `/dashboard` sin mensaje.
 * - `redirect-login`: redirige a `/login` (sin sesión).
 *
 * Mientras el plan se carga (`planStatus === 'loading'`) y la ruta limita planes,
 * muestra un estado de carga y no decide, para no denegar por un plan aún
 * desconocido. Una ruta sin entrada en el registro se deniega (Req 2.8).
 */
export function RoleRouteGuard() {
  const { claims, isAuthenticated, plan, planStatus } = useAuth()
  const { pathname } = useLocation()

  const session =
    isAuthenticated && claims ? { role: claims.role, plan } : null

  // Plan en carga y ruta que depende del plan: esperar sin decidir.
  if (session && planStatus === 'loading') {
    const entry = routeAccess.find((e) => e.path === normalizePath(pathname))
    if (entry?.allowedPlans) {
      return (
        <div
          role="status"
          aria-live="polite"
          className="flex items-center justify-center p-8 text-sm text-gray-500"
        >
          Cargando...
        </div>
      )
    }
  }

  const decision = decideAccess(pathname, session)

  if (decision === 'redirect-login') return <Navigate to="/login" replace />
  if (decision === 'redirect-dashboard') return <Navigate to="/dashboard" replace />
  return <Outlet />
}
