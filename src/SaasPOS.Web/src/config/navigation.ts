import type { NavItem } from '../types/navigation'
import {
  decideAccess,
  routeAccess,
  type AccessSession,
  type RouteAccessEntry,
} from './routeAccess'

/**
 * Deriva el menú lateral del registro de rutas: una entrada aparece si y solo si
 * `decideAccess` devuelve `allow` para la sesión y la ruta tiene `menu` no nulo.
 *
 * Sin sesión no hay menú. Mientras el plan no está cargado (`plan` nulo), las
 * rutas con `allowedPlans` se deniegan en `decideAccess`, por lo que no aparecen.
 * Conserva el orden del registro.
 */
export function getMenuItemsFor(
  session: AccessSession | null,
  registry: readonly RouteAccessEntry[] = routeAccess,
): NavItem[] {
  if (session === null) return []
  const items: NavItem[] = []
  for (const entry of registry) {
    if (entry.menu === null) continue
    if (decideAccess(entry.path, session, registry) !== 'allow') continue
    items.push({
      id: entry.id,
      label: entry.menu.label,
      path: entry.path,
      icon: entry.menu.icon,
    })
  }
  return items
}
