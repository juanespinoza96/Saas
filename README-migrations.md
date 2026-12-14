# Migraciones EF Core — SaaS POS

Guía operativa para gestionar el esquema de base de datos mediante Entity Framework Core Migrations.

---

## Prerequisitos

| Herramienta | Versión mínima | Instalación |
|-------------|---------------|-------------|
| .NET SDK | 9.0 | [dotnet.microsoft.com](https://dotnet.microsoft.com/download) |
| dotnet-ef | 9.0+ | `dotnet tool install --global dotnet-ef` |
| PostgreSQL | 15+ | Instancia local o remota |

### Connection String

El connection string se configura en `src/SaasPOS.Api/appsettings.json` (o `appsettings.Development.json`):

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5432;Database=saaspos;Username=postgres;Password=tu_password"
  }
}
```

> **Nota:** En producción, usar variables de entorno o un gestor de secretos en lugar de almacenar credenciales en archivos de configuración.

---

## Comandos Principales

Todos los comandos se ejecutan desde la **raíz de la solución** (`SaasPOS.slnx`).

### Listar migraciones existentes

```bash
dotnet ef migrations list \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

### Agregar una nueva migración

```bash
dotnet ef migrations add <NombreDescriptivo> \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

Ejemplo:
```bash
dotnet ef migrations add AddCampoDescuento \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

### Aplicar migraciones pendientes

```bash
dotnet ef database update \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

### Revertir a una migración específica (rollback)

```bash
dotnet ef database update <NombreMigracionDestino> \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

Para revertir **todas** las migraciones (esquema limpio):

```bash
dotnet ef database update 0 \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

### Eliminar la última migración (no aplicada)

```bash
dotnet ef migrations remove \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

> **Importante:** Solo funciona si la migración NO ha sido aplicada a la base de datos.

### Generar script SQL para producción

```bash
dotnet ef migrations script \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api \
  --output migrations-initial.sql \
  --idempotent
```

El flag `--idempotent` genera un script seguro para ejecutar múltiples veces (verifica en `__EFMigrationsHistory` antes de aplicar cada migración).

Para generar un script desde una migración específica hasta otra:

```bash
dotnet ef migrations script MigracionOrigen MigracionDestino \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api \
  --output migration-delta.sql \
  --idempotent
```

---

## Reglas Operativas

### 1. Nunca modificar migraciones ya aplicadas

Una vez que una migración ha sido aplicada en **cualquier entorno** (desarrollo compartido, staging o producción), **NO se debe modificar**. Si se necesita corregir algo, crear una nueva migración con los cambios necesarios.

### 2. Nombrar migraciones descriptivamente

Usar nombres que describan el cambio realizado:
- ✅ `AddPaymentFields`
- ✅ `CreateIndexOnVentasFecha`
- ✅ `AddJtiRevocados`
- ❌ `Update1`
- ❌ `Fix`
- ❌ `Cambios`

### 3. Probar antes de desplegar

Antes de hacer merge a la rama principal:
1. Aplicar la migración en una base de datos limpia
2. Verificar que el rollback funciona sin errores
3. Verificar que los datos existentes no se pierden (si aplica)

### 4. Una migración por cambio lógico

Cada migración debe representar un cambio atómico y coherente. No mezclar cambios no relacionados en una sola migración.

### 5. No usar `EnsureCreated()` fuera de tests

`EnsureCreated()` está reservado exclusivamente para tests de integración con Testcontainers. En desarrollo y producción, siempre usar migraciones.

### 6. Versionar las migraciones en Git

La carpeta `src/SaasPOS.Infrastructure/Data/Migrations/` debe estar versionada en el repositorio. Nunca agregar esta carpeta al `.gitignore`.

---

## Flujo de Trabajo para Producción

### Paso 1: Generar el script SQL

```bash
dotnet ef migrations script \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api \
  --output migration-produccion.sql \
  --idempotent
```

### Paso 2: Revisión por el DBA

El DBA revisa el script generado para verificar:
- No hay operaciones destructivas inesperadas (DROP TABLE, DROP COLUMN)
- Los índices y constraints son apropiados
- No hay bloqueos largos en tablas con muchos registros
- El script es idempotente (puede ejecutarse múltiples veces sin error)

### Paso 3: Aplicar en staging

Ejecutar el script SQL en el entorno de staging primero y validar que la aplicación funciona correctamente con el nuevo esquema.

### Paso 4: Aplicar en producción

Ejecutar el script SQL en producción durante una ventana de mantenimiento (si incluye cambios destructivos) o directamente si son cambios aditivos.

### Paso 5: Verificar

Confirmar que la tabla `__EFMigrationsHistory` registra las migraciones aplicadas:

```sql
SELECT * FROM "__EFMigrationsHistory" ORDER BY "MigrationId";
```

---

## Procedimiento de Rollback

### Rollback en desarrollo

```bash
# Revertir a la migración anterior
dotnet ef database update <MigraciónAnterior> \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api

# Eliminar la migración fallida del código
dotnet ef migrations remove \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

### Rollback en producción

1. Generar el script de rollback:
```bash
dotnet ef migrations script MigracionActual MigracionAnterior \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api \
  --output rollback.sql
```

2. Revisar el script con el DBA
3. Aplicar en staging para validar
4. Aplicar en producción

> **⚠️ Precaución:** Un rollback puede causar pérdida de datos si la migración agregó columnas que ya contienen datos. Siempre hacer backup antes de revertir en producción.

---

## Migraciones Existentes

| Migración | Descripción |
|-----------|-------------|
| `20261014194408_InitialBaseline` | Baseline única: crea todo el esquema actual (tablas, índices, FKs) más los seeds de `ConfiguracionesComprobante` y el UPDATE legacy de `Ventas.TipoComprobante`. Colapsa la cadena anterior de 7 migraciones, que era inaplicable por un orden ALTER-antes-de-CREATE. |
| `20261014210435_AddJtiRevocados` | Crea la tabla `JtiRevocados` (revocación de JTI individual persistida), con índice único sobre `Jti` e índice sobre `Expiracion`. |
| `20261016025512_LogAuditoriaComercioIdNullable` | Hace `LogsAuditoria.ComercioId` nullable y cambia la FK a `ON DELETE SET NULL`, para registrar eventos de seguridad a nivel de sistema sin violar la integridad referencial. |
| `20261127155103_AddCobroLicenciaMensualidadYMotivoSuspension` | Separa licencia (pago único) y mensualidad: añade `Planes.CuotaMensual`, `Comercios.MotivoSuspension` (`Mora`, `Administrativa`, `TrialExpirado`), `PagosComercio.Tipo` (`Mensualidad`/`Licencia`) y `PagosComercio.PlanId` (FK `Restrict`), con índice único parcial `ux_pagoscomercio_licencia` (una licencia por comercio). Rellena `CuotaMensual` de los planes (50, 200, 420) y el motivo de los comercios ya suspendidos. |
| `20261213222551_AddUsuariosDuenoActivoUnico` | Crea el índice único parcial `ux_usuarios_dueno_activo` sobre `Usuarios.ComercioId` con filtro `"Rol" = 'Dueño' AND "Activo"`: a lo sumo un Dueño activo por comercio. Convive con `idx_usuarios_comercio` (que se conserva). **Requiere verificación previa** (ver abajo). |

**Total vigente: 5 migraciones**, en el orden de la tabla.

### Verificación previa a `ux_usuarios_dueno_activo`

El índice falla al crearse si algún comercio ya tiene más de un Dueño activo. Antes de aplicar la migración (o el script idempotente) en una base con datos, ejecutar:

```sql
SELECT "ComercioId", COUNT(*) AS duenos_activos
FROM "Usuarios"
WHERE "Rol" = 'Dueño' AND "Activo"
GROUP BY "ComercioId"
HAVING COUNT(*) > 1;
```

Si devuelve filas, desactivar (`Activo = false`) los Dueños sobrantes de cada comercio antes de continuar. Si no devuelve filas, la migración es segura.

---

## Validación de deriva de esquema

Para garantizar que las migraciones versionadas describen exactamente el modelo EF actual, existe un test de integración `SchemaDriftTests` en `src/SaasPOS.Tests/Integration/SchemaDriftTests.cs`. Sobre una base limpia levantada con Testcontainers.PostgreSQL, el test:

1. Aplica **todas** las migraciones con `MigrateAsync()`.
2. Verifica que las 4 migraciones vigentes queden registradas en `__EFMigrationsHistory`.
3. Afirma `Assert.False(context.Database.HasPendingModelChanges())`.

### Por qué `HasPendingModelChanges()` y no inspección de `information_schema`

El test usa `HasPendingModelChanges()` en lugar de inspeccionar `information_schema` columna por columna porque:

- **Compara el modelo correcto:** `HasPendingModelChanges()` contrasta el modelo EF compilado contra el snapshot de la última migración (`AppDbContextModelSnapshot.cs`), que es justo lo que queremos validar: que no haya deriva entre modelo y migraciones.
- **Es nativo de EF Core 9:** no depende del dialecto SQL ni de la versión del motor, y entrega un veredicto binario estable (hay o no hay cambios pendientes).
- **Inspeccionar `information_schema` sería frágil:** obligaría a replicar el mapeo CLR→PostgreSQL de Npgsql, produciría falsos positivos por diferencias de precisión/escala/colación y acoplaría el test a la versión concreta del proveedor.

El test se ejecuta con `dotnet test` como un test de migración más; no hay pipeline CI asociado.

---

## Aplicación en producción (camino futuro — NO ejecutado en esta etapa)

Hoy, en **Development**, el esquema se monta con `EnsureCreated()` (invocado en `Program.cs` únicamente en Development). **En esta etapa NO se aplica ningún mecanismo automático de migraciones en producción.** Esta sección documenta las vías recomendadas para el futuro, que **no se ejecutan ahora**:

1. **Script idempotente revisado por el DBA:** aplicar `migrations-initial.sql` (revisado y aprobado por el DBA), siguiendo el flujo ya descrito en "Flujo de Trabajo para Producción".
2. **`Migrate()` / `MigrateAsync()` controlado al arranque:** aplicar las migraciones de forma controlada al iniciar la aplicación, con las precauciones de reconciliación necesarias. En particular, las bases creadas con `EnsureCreated()` **NO** tienen la tabla `__EFMigrationsHistory` y, por tanto, **no son directamente compatibles** con `MigrateAsync()` (ver "Recrear la base de datos de desarrollo").

> **Restricción:** `EnsureCreated()` queda limitado a Development y a la suite de tests. Nunca debe usarse en producción.

---

## Recrear la base de datos de desarrollo

Una base creada con `EnsureCreated()` **NO** contiene la tabla `__EFMigrationsHistory`. Por eso `MigrateAsync()` / `dotnet ef database update` no la reconoce como migrada y puede fallar o intentar recrear objetos que ya existen. Para pasar al flujo de migraciones hay que partir de una base limpia.

Procedimiento (drop + migrate):

1. **Backup:** si hay datos que conservar, respaldarlos antes de continuar.
2. **Dropear/recrear la base vacía:** eliminar la base de desarrollo y volver a crearla sin objetos.
3. **Aplicar migraciones:**
   ```bash
   dotnet ef database update \
     --project src/SaasPOS.Infrastructure \
     --startup-project src/SaasPOS.Api
   ```
4. **Verificar que no hay cambios pendientes:**
   ```bash
   dotnet ef migrations has-pending-model-changes \
     --project src/SaasPOS.Infrastructure \
     --startup-project src/SaasPOS.Api
   ```

---

## Estructura del Proyecto de Migraciones

```
src/SaasPOS.Infrastructure/
├── Data/
│   ├── AppDbContext.cs                                      # DbContext principal
│   ├── DesignTimeDbContextFactory.cs                        # Factory para design-time (migraciones)
│   ├── Configurations/                                      # EntityTypeConfiguration<T> por entidad
│   └── Migrations/
│       ├── 20261014194408_InitialBaseline.cs                # Baseline única (todo el esquema)
│       ├── 20261014194408_InitialBaseline.Designer.cs
│       ├── 20261014210435_AddJtiRevocados.cs                # Tabla JtiRevocados
│       ├── 20261014210435_AddJtiRevocados.Designer.cs
│       ├── 20261016025512_LogAuditoriaComercioIdNullable.cs # LogsAuditoria.ComercioId nullable
│       ├── 20261016025512_LogAuditoriaComercioIdNullable.Designer.cs
│       ├── 20261127155103_AddCobroLicenciaMensualidadYMotivoSuspension.cs  # Licencia, mensualidad y motivo de suspensión
│       ├── 20261127155103_AddCobroLicenciaMensualidadYMotivoSuspension.Designer.cs
│       ├── 20261213222551_AddUsuariosDuenoActivoUnico.cs    # Índice único parcial del Dueño activo
│       ├── 20261213222551_AddUsuariosDuenoActivoUnico.Designer.cs
│       └── AppDbContextModelSnapshot.cs                     # Estado actual del modelo
```

---

## Resolución de Problemas

### Error: "No migrations were found"

Verificar que el flag `--project` apunta al proyecto correcto:
```bash
--project src/SaasPOS.Infrastructure
```

### Error: "Unable to create a 'DbContext'"

Verificar que:
1. El `DesignTimeDbContextFactory` existe en `SaasPOS.Infrastructure/Data/`
2. El `appsettings.json` en `SaasPOS.Api` tiene el connection string configurado
3. El flag `--startup-project` apunta a `src/SaasPOS.Api`

### Error: "The migration has already been applied"

Si necesitas regenerar una migración ya aplicada, primero revierte:
```bash
dotnet ef database update <MigraciónAnterior> \
  --project src/SaasPOS.Infrastructure \
  --startup-project src/SaasPOS.Api
```

Luego elimina y recrea la migración.

### Conflicto de migraciones en Git

Si dos desarrolladores crean migraciones simultáneamente:
1. El segundo developer revierte su migración local
2. Hace pull de la rama principal
3. Regenera su migración sobre el nuevo snapshot

---

## Scripts de Utilidad

- `migrations-initial.sql` — Script SQL idempotente con todas las migraciones, listo para uso del DBA en producción.
