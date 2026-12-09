# Propuesta B-11: actualizar `product.md` y `Caracteristicas_Proyecto.txt`

**Estado:** APROBADA Y APLICADA. El dueño aprobó todos los cambios y se aplicaron en `product.md` y `Caracteristicas_Proyecto.txt`.
**Origen:** spec `cobro-licencia-mensualidad-y-suspension`, tarea 8.3 (backlog B-11).
**Referencias:** `docs/adr/002-licencia-unica-y-mensualidad-por-plan.md`, `docs/02-reglas-de-negocio.md` (RN-SUSC-02, 07, 10 a 12, 15 a 21; RN-TRIAL-07, 08; RN-PLAN-11).

## Modelo implementado (referencia)

- **Licencia** de pago único por cliente, sin prorrateo: Básico 350, Intermedio 750, Empresarial 1200 (`Plan.Precio`).
- **Mensualidad** (`Plan.CuotaMensual`): Básico 50, Intermedio 200, Empresarial 420. Corte el día 3. Solo el primer ciclo se prorratea: mensualidad / días del mes de inicio x días hasta el próximo día 3.
- **Prueba gratuita:** 15 días sin ningún cobro. Al terminar, el comercio queda suspendido con motivo `TrialExpirado`.
- **Suspensión con motivo:** `Mora` (automática, 3 días después del corte sin pago), `Administrativa` (manual del SuperAdmin) y `TrialExpirado`.
- **Pago sobre un trial:** se rechaza con 409 `TRIAL_REQUIERE_CONVERSION`. Se reactiva convirtiendo el trial a plan de pago.
- **Reactivación por pago:** solo si el motivo es `Mora`. Reactivar nunca vuelve a cobrar la licencia.
- **Cambio de plan:** sincroniza comercio y suscripción sin cobro, también sobre un trial. El cobro (diferencia de licencia, licencia completa, cargo de gestión de 50 por bajada) queda diferido al backlog B-15.

## Resumen de cambios

| # | Archivo | Línea(s) | Tipo |
|---|---|---|---|
| 1 | `.kiro/steering/product.md` | 10 | Corrección (precio ambiguo y "middleware" inexistente) |
| 2 | `.kiro/steering/product.md` | 16 | Corrección (middleware de suscripción inexistente) |
| 3 | `.kiro/steering/product.md` | 21 | Ampliación (suspensión con motivo, trial, pago sobre trial) |
| 4 | `Caracteristicas_Proyecto.txt` | 215-216 | Precisión (suspensión automática solo por mora, con motivo) |
| 5 | `Caracteristicas_Proyecto.txt` | 218-221 | Corrección (fórmula usa `precioPlan`, que es la licencia) |
| 6 | `Caracteristicas_Proyecto.txt` | 210 | Precisión (el corte también procesa los trials) |
| 7 | `Caracteristicas_Proyecto.txt` | tras 221 | Adición (cambio de plan y reglas de trial) |

El texto de `Caracteristicas_Proyecto.txt` líneas 27-34 (sección 2.1) **ya distingue licencia y mensualidad** con los valores correctos. No requiere cambio de precios. Solo conviene quitar la frase "la mensualidad se implementa en la spec ..." porque ya está implementada (cambio 8).

---

## Cambios en `.kiro/steering/product.md`

### Cambio 1: planes y precios (línea 10)

**Texto actual:**

```
- **Subscription Plans**: Three tiers (Básico $350, Intermedio $750, Empresarial $1200) that gate features via middleware.
```

**Texto propuesto:**

```
- **Subscription Plans**: Three tiers (Básico, Intermedio, Empresarial) that gate features via `SubscriptionGuard`. Each plan has two charges: a one-time software **license** per client (Básico $350, Intermedio $750, Empresarial $1200; never prorated) and a **monthly fee** (Básico $50, Intermedio $200, Empresarial $420; cut on day 3, only the first cycle is prorated).
```

Motivo: presenta 350/750/1200 como el precio del plan. Son la licencia de pago único; la mensualidad es otro valor. El texto actual repite el error que el ADR 002 corrigió.

### Cambio 2: aplicación de los límites (línea 16)

**Texto actual:**

```
- Subscription middleware enforces plan limits (users, branches, dynamic attributes, roles, reports, SRI invoicing).
```

**Texto propuesto:**

```
- `SubscriptionGuard` (invoked by controllers; there is no subscription middleware) enforces plan limits (users, branches, dynamic attributes, roles, reports, SRI invoicing).
```

Motivo: `Caracteristicas_Proyecto.txt` (sección 2.1) ya aclara que no existe un middleware de suscripción. Este cambio es opcional y no pertenece al cobro, pero se incluye para dejar ambos documentos coherentes (el cambio 1 también corrige "via middleware").

### Cambio 3: servicios en segundo plano y suspensión (línea 21)

**Texto actual:**

```
- Background services: daily billing cuts (notifications → suspension after 3 days overdue), async email queue with retries.
```

**Texto propuesto (reemplaza la línea y añade tres viñetas):**

```
- Background services: daily billing cuts (trials first, then "por vencer" 7 days before the cut, "en mora" on the cut day, suspension 3 days after the cut without payment), async email queue with retries.
- Free trial: 15 days, no charge. On expiry the commerce is suspended with reason `TrialExpirado`. A payment on a trial is rejected (409 `TRIAL_REQUIERE_CONVERSION`); the commerce is reactivated by converting the trial to a paid plan.
- Suspension carries a reason: `Mora` (automatic), `Administrativa` (manual, SuperAdmin) or `TrialExpirado`. A monthly-fee payment reactivates a commerce only when the reason is `Mora`. Reactivating never charges the license again.
- Plan change: syncs the commerce and the subscription without any charge (also on a trial). The charge for plan changes is deferred (backlog B-15).
```

Motivo: la línea actual no menciona el motivo de la suspensión ni el trial, y la suspensión ya no es única (RN-SUSC-07, 10, 12; RN-TRIAL-07, 08).

---

## Cambios en `Caracteristicas_Proyecto.txt`

### Cambio 4: suspensión automática (líneas 215-216)

**Texto actual:**

```
  • 3 días después del corte sin pago → Suspensión automática del comercio 
    (invalida todas las sesiones activas)
```

**Texto propuesto:**

```
  • 3 días después del corte sin pago → Suspensión automática del comercio
    con motivo "Mora" (invalida todas las sesiones activas). Un pago de la
    mensualidad lo reactiva solo si el motivo es "Mora". La suspensión manual
    del SuperAdmin ("Administrativa") y la de fin de prueba ("TrialExpirado")
    no se levantan con un pago.
```

### Cambio 5: cuota proporcional (líneas 218-221)

**Texto actual:**

```
Al contratar un plan fuera del día de corte (día 3), calcula una cuota 
proporcional:

  cuota = (precioPlan / díasTotalesMes) × díasRestantesHastaDía3
```

**Texto propuesto:**

```
Al contratar un plan fuera del día de corte (día 3), calcula una cuota
proporcional de la mensualidad (la licencia nunca se prorratea):

  cuota = (mensualidadPlan / díasDelMesDeInicio) × díasHastaElProximoDía3

  (redondeada a 2 decimales; si el inicio es un día 3 se cobra la mensualidad
  completa). Ejemplo, inicio el 25-nov (30 días): Básico 13.33, Intermedio
  53.33, Empresarial 112.00.
```

Motivo: `precioPlan` es `Plan.Precio`, que hoy significa licencia. La fórmula implementada usa `Plan.CuotaMensual` (`CicloCobro.CuotaProporcional`).

### Cambio 6: encabezado del corte diario (línea 210)

**Texto actual:**

```
Ejecuta a las 00:00 cada día. Revisa todas las suscripciones activas y aplica:
```

**Texto propuesto:**

```
Ejecuta a las 00:00 cada día. Primero procesa las pruebas gratuitas (a los 15
días el comercio pasa a "Trial_Expirado" y se suspende con motivo
"TrialExpirado"; avisos con 5 y 2 días restantes). Luego revisa las
suscripciones de pago y aplica:
```

### Cambio 7: nueva subsección tras la fórmula (después de la línea 221)

**Texto actual:** no existe.

**Texto propuesto (insertar antes de la sección 3.2):**

```
Reglas de cobro relacionadas:

  • Licencia: pago único por cliente. Se registra en el alta manual o al
    convertir un trial. Una licencia pendiente no bloquea ni suspende.
  • Pago sobre un trial: se rechaza (409 TRIAL_REQUIERE_CONVERSION). Primero
    hay que convertir el trial a plan de pago; la conversión cobra la
    mensualidad proporcional desde el fin real del trial hasta el siguiente
    día 3.
  • Cambio de plan: sincroniza el comercio y la suscripción sin cobro, también
    durante un trial. Los límites del plan nuevo rigen de inmediato y la
    mensualidad nueva desde el siguiente corte. El cobro del cambio (diferencia
    de licencia, licencia completa, cargo de gestión de 50 por bajada) está
    diferido (backlog B-15).
```

### Cambio 8: sección 2.1 (líneas 28-29)

**Texto actual:**

```
tiene dos cobros distintos (valores acordados por el dueño; la mensualidad se
implementa en la spec cobro-licencia-mensualidad-y-suspension):
```

**Texto propuesto:**

```
tiene dos cobros distintos (valores acordados por el dueño):
```

Motivo: la mensualidad ya está implementada.

---

## Observaciones fuera del alcance de esta propuesta

- `docs/adr/002-...md` cita `Caracteristicas_Proyecto.txt` línea 27 y `product.md` línea 10 como fuentes de los valores. Al aplicar los cambios, actualizar esas referencias de línea si se desplazan.
- `docs/02-reglas-de-negocio.md` (nota tras RN-PLAN-11) dice que `product.md` menciona $350, $750 y $1200 sin distinguirlos. Tras aprobar y aplicar el cambio 1, esa nota debe actualizarse.

## Decisión del dueño

- [x] Aprobar todos los cambios. **Aprobada y aplicada.** Seguimientos aplicados: nota tras RN-PLAN-11 y DISC-14 en `docs/02-reglas-de-negocio.md`, y referencias de línea del ADR 002.
- [ ] Aprobar solo los cambios: ____________
- [ ] Rechazar / ajustar: ____________

