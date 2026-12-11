import type { UserRole } from '../types/auth'

/**
 * Nombre del plan de suscripción tal como lo devuelve
 * `GET /api/tenants/configuracion` (`planNivel`). El JWT no lleva claim de plan.
 */
export type PlanName = 'Básico' | 'Intermedio' | 'Empresarial'

/** Estado de carga del plan en la sesión. */
export type PlanStatus = 'loading' | 'ready' | 'unknown'

/** Entrada del registro de rutas: fuente única para menú y guard. */
export interface RouteAccessEntry {
  /** Identificador estable (también usado por el menú). */
  id: string
  /** Ruta exacta del router. */
  path: string
  /** Roles autorizados. Una lista vacía no está permitida: se deniega. */
  allowedRoles: readonly UserRole[]
  /** Planes en los que la ruta está disponible. Ausente = todos. */
  allowedPlans?: readonly PlanName[]
  /** Datos del menú lateral; null = la ruta no aparece en el menú. */
  menu: { label: string; icon: string } | null
}

/** Sesión mínima que necesita la decisión de acceso. */
export interface AccessSession {
  role: UserRole
  /** Plan del comercio; null/undefined = desconocido o aún no cargado. */
  plan?: PlanName | null
}

/** Resultado de evaluar el acceso a una ruta. */
export type AccessDecision = 'allow' | 'redirect-login' | 'redirect-dashboard'

/** Rutas públicas, fuera del registro (no requieren autenticación). */
export const PUBLIC_PATHS = ['/login', '/recuperar-password'] as const

const TODOS: readonly UserRole[] = ['Dueño', 'Gerente', 'Supervisor', 'Cajero', 'Bodeguero']

/** Registro único de las 15 rutas autenticadas del POS (matriz del Requisito 3). */
export const routeAccess: readonly RouteAccessEntry[] = [
  { id: 'dashboard', path: '/dashboard', allowedRoles: TODOS, menu: { label: 'Dashboard', icon: 'home' } },
  { id: 'notificaciones', path: '/notificaciones', allowedRoles: TODOS, menu: { label: 'Notificaciones', icon: 'bell' } },
  { id: 'cambiar-password', path: '/cambiar-password', allowedRoles: TODOS, menu: null },
  { id: 'pos', path: '/pos', allowedRoles: ['Dueño', 'Gerente', 'Cajero'], menu: { label: 'Punto de Venta', icon: 'shopping-cart' } },
  { id: 'pos-bar', path: '/pos-bar', allowedRoles: ['Dueño', 'Gerente', 'Cajero'], menu: { label: 'Punto de Venta (Bar)', icon: 'coffee' } },
  { id: 'clientes', path: '/clientes', allowedRoles: ['Dueño', 'Gerente', 'Cajero'], menu: { label: 'Clientes', icon: 'users' } },
  { id: 'productos', path: '/productos', allowedRoles: ['Dueño', 'Gerente'], menu: { label: 'Productos', icon: 'package' } },
  { id: 'categorias', path: '/categorias', allowedRoles: ['Dueño', 'Gerente'], menu: { label: 'Categorías y Atributos', icon: 'tag' } },
  { id: 'inventario', path: '/inventario', allowedRoles: ['Dueño', 'Gerente', 'Bodeguero'], menu: { label: 'Inventario / Stock', icon: 'archive' } },
  {
    id: 'reportes',
    path: '/reportes',
    allowedRoles: ['Dueño', 'Gerente', 'Supervisor'],
    allowedPlans: ['Intermedio', 'Empresarial'],
    menu: { label: 'Reportes', icon: 'bar-chart' },
  },
  { id: 'usuarios', path: '/usuarios', allowedRoles: ['Dueño', 'Gerente'], menu: { label: 'Usuarios', icon: 'user-plus' } },
  { id: 'sucursales', path: '/sucursales', allowedRoles: ['Dueño', 'Gerente'], menu: { label: 'Sucursales', icon: 'map-pin' } },
  { id: 'configuracion', path: '/configuracion', allowedRoles: ['Dueño', 'Gerente'], menu: { label: 'Configuración', icon: 'settings' } },
  { id: 'comprobantes', path: '/configuracion/comprobantes', allowedRoles: ['Dueño', 'Gerente'], menu: null },
  {
    id: 'chat-ia',
    path: '/chat-ia',
    allowedRoles: ['Dueño', 'Gerente'],
    allowedPlans: ['Empresarial'],
    menu: { label: 'Chat IA', icon: 'message-circle' },
  },
]

/** Quita la cadena de consulta, el fragmento y las barras finales (conserva "/"). */
export function normalizePath(path: string): string {
  const sinConsulta = path.split(/[?#]/)[0] ?? ''
  const sinBarra = sinConsulta.replace(/\/+$/, '')
  return sinBarra === '' ? '/' : sinBarra
}

/**
 * Decisión de acceso pura (sin React). Política por defecto: DENEGAR.
 * Un plan desconocido o ausente deniega las rutas que limitan planes.
 */
export function decideAccess(
  path: string,
  session: AccessSession | null,
  registry: readonly RouteAccessEntry[] = routeAccess,
): AccessDecision {
  const normalizada = normalizePath(path)
  // Rutas públicas: siempre permitidas.
  if ((PUBLIC_PATHS as readonly string[]).includes(normalizada)) return 'allow'
  // Sin sesión: a login.
  if (session === null) return 'redirect-login'
  const entry = registry.find((e) => e.path === normalizada)
  // Deny-by-default: ruta sin entrada o con lista de roles vacía.
  if (!entry || entry.allowedRoles.length === 0) return 'redirect-dashboard'
  if (!entry.allowedRoles.includes(session.role)) return 'redirect-dashboard'
  if (entry.allowedPlans) {
    const plan = session.plan
    if (!plan || !entry.allowedPlans.includes(plan)) return 'redirect-dashboard'
  }
  return 'allow'
}
