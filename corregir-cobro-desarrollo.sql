-- ============================================================
-- corregir-cobro-desarrollo.sql
-- Spec: cobro-licencia-mensualidad-y-suspension, tarea 7.1
--
-- Corrige los datos de cobro de la base de DESARROLLO para que
-- coincidan con el modelo licencia (pago único) + mensualidad:
--   1. Suscripciones.MontoCuota con la mensualidad real.
--   2. PagosComercio.MontoPagado de los 3 pagos de ejemplo.
--   3. Un pago Tipo = 'Licencia' por comercio (ids 1 a 7).
--
-- Requisitos previos:
--   - La migración AddCobroLicenciaMensualidadYMotivoSuspension ya
--     está aplicada (columnas PagosComercio.Tipo y PlanId, índice
--     único parcial ux_pagoscomercio_licencia).
--   - Respaldo de la base confirmado (tarea 7.3).
--
-- Es idempotente: puede ejecutarse varias veces con el mismo resultado.
-- No toca Planes.Precio, fechas ni estados de las suscripciones.
-- ============================================================

BEGIN;

-- ------------------------------------------------------------
-- 1. Cuota mensual de las suscripciones
--    id 1 = 420 (Empresarial), ids 2 y 4 = 50 (Básico),
--    ids 5, 6 y 7 = 200 (Intermedio), id 3 = 154.84 (proporcional).
-- ------------------------------------------------------------
UPDATE "Suscripciones" SET "MontoCuota" = 420.00 WHERE "Id" = 1;
UPDATE "Suscripciones" SET "MontoCuota" = 50.00  WHERE "Id" IN (2, 4);
UPDATE "Suscripciones" SET "MontoCuota" = 200.00 WHERE "Id" IN (5, 6, 7);
UPDATE "Suscripciones" SET "MontoCuota" = 154.84 WHERE "Id" = 3;

-- ------------------------------------------------------------
-- 2. Pagos de mensualidad de ejemplo
--    Se fija Tipo = 'Mensualidad' y el monto corregido.
-- ------------------------------------------------------------
UPDATE "PagosComercio" SET "MontoPagado" = 420.00, "Tipo" = 'Mensualidad' WHERE "Id" = 1;
UPDATE "PagosComercio" SET "MontoPagado" = 50.00,  "Tipo" = 'Mensualidad' WHERE "Id" = 2;
UPDATE "PagosComercio" SET "MontoPagado" = 154.84, "Tipo" = 'Mensualidad' WHERE "Id" = 3;

-- ------------------------------------------------------------
-- 3. Pago de licencia por comercio (ids 1 a 7)
--    - PlanId: plan actual del comercio.
--    - MontoPagado: Planes.Precio (licencia única).
--    - FechaPago: fecha de registro del comercio (zona de Ecuador).
--    - SuscripcionId: la suscripción más reciente del comercio
--      (columna obligatoria).
--    - RegistradoPor: el SuperAdmin de menor id (columna obligatoria).
--    No se duplica si el comercio ya tiene una licencia (el índice
--    único parcial ux_pagoscomercio_licencia también lo impide).
-- ------------------------------------------------------------
INSERT INTO "PagosComercio"
    ("ComercioId", "SuscripcionId", "MontoPagado", "FechaPago",
     "MetodoPago", "Referencia", "RegistradoPor", "Tipo", "PlanId")
SELECT
    c."Id",
    s."Id",
    p."Precio",
    (c."FechaRegistro" AT TIME ZONE 'America/Guayaquil')::date,
    'Transferencia',
    'LIC-' || c."Id",
    (SELECT MIN(u."Id") FROM "Usuarios" u WHERE u."Rol" = 'SuperAdmin'),
    'Licencia',
    c."PlanId"
FROM "Comercios" c
JOIN "Planes" p ON p."Id" = c."PlanId"
JOIN LATERAL (
    SELECT s2."Id"
    FROM "Suscripciones" s2
    WHERE s2."ComercioId" = c."Id"
    ORDER BY s2."Id" DESC
    LIMIT 1
) s ON TRUE
WHERE c."Id" BETWEEN 1 AND 7
  AND (SELECT MIN(u."Id") FROM "Usuarios" u WHERE u."Rol" = 'SuperAdmin') IS NOT NULL
  AND NOT EXISTS (
      SELECT 1 FROM "PagosComercio" pc
      WHERE pc."ComercioId" = c."Id" AND pc."Tipo" = 'Licencia'
  );

-- Mantener la secuencia de Id alineada con los datos existentes.
SELECT setval(pg_get_serial_sequence('"PagosComercio"', 'Id'),
              (SELECT MAX("Id") FROM "PagosComercio"));

COMMIT;
