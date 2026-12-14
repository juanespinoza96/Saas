using SaasPOS.Domain.Entities;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Admin;

/// <summary>Plan del comercio sembrado para las pruebas del alta del Dueño.</summary>
public enum PlanPrueba
{
    Basico = 1,
    Intermedio = 2,
    Empresarial = 3
}

/// <summary>
/// Base de las pruebas de integración del alta del Dueño desde el SuperAdmin
/// (spec alta-dueno-desde-superadmin, requisito 8.2).
/// Limpia la base, siembra los tres planes y el SuperAdmin (Id=999), y deja el cliente
/// autenticado como SuperAdmin. Ofrece apoyos para sembrar un comercio con plan, estado de
/// comercio y estado de suscripción configurables, reutilizando <see cref="TestDataBuilder"/>.
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Admin")]
public abstract class AltaDuenoIntegrationTestBase : IntegrationTestBase
{
    /// <summary>Identificador del SuperAdmin sembrado por <c>SeedSuperAdminAsync</c>.</summary>
    protected const int SuperAdminId = 999;

    protected AltaDuenoIntegrationTestBase(PostgresFixture fixture) : base(fixture) { }

    // Secreto de cifrado AES-256 de la contraseña temporal; el servicio deriva la clave vía SHA-256.
    private const string EncryptionKeyName = "PASSWORD_RECOVERY_ENCRYPTION_KEY";
    private const string EncryptionKeyValue = "clave-integracion-alta-dueno-superadmin-2026!";

    public override async Task InitializeAsync()
    {
        // El host resuelve AesPasswordEncryptionService, que lee el secreto desde IConfiguration con
        // reserva a la variable de entorno. En el entorno de prueba no hay appsettings con ese secreto;
        // sin él, el cifrado de la temporal lanza una excepción y el alta responde 500.
        Environment.SetEnvironmentVariable(EncryptionKeyName, EncryptionKeyValue);

        await base.InitializeAsync();
        await CleanDatabaseAsync();
        await SembrarPlanesAsync();
        await SeedSuperAdminAsync();
        AutenticarComoSuperAdmin();
    }

    /// <summary>Autentica el cliente HTTP como SuperAdmin (Id=999, sin comercio).</summary>
    protected void AutenticarComoSuperAdmin() => AuthenticateAs(SuperAdminId, 0, "SuperAdmin");

    /// <summary>Siembra los tres planes con sus límites reales (Básico, Intermedio, Empresarial).</summary>
    private async Task SembrarPlanesAsync()
    {
        await using var db = CreateDbContext();
        db.Planes.AddRange(
            new Plan { Id = 1, Nombre = "Básico", Precio = 350m, CuotaMensual = 50m, LimiteUsuarios = 2, LimiteAtributos = 2, LimiteSucursales = 1 },
            new Plan { Id = 2, Nombre = "Intermedio", Precio = 750m, CuotaMensual = 200m, LimiteUsuarios = 3, LimiteAtributos = 5, LimiteSucursales = 0 },
            new Plan { Id = 3, Nombre = "Empresarial", Precio = 1200m, CuotaMensual = 420m, LimiteUsuarios = 0, LimiteAtributos = 0, LimiteSucursales = 0 });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Siembra un comercio sin usuarios con el plan, el estado de comercio y el estado de
    /// suscripción indicados. Por defecto: plan Básico, comercio Activo y suscripción Activa.
    /// Si el comercio está Suspendido, se fija el motivo indicado.
    /// </summary>
    protected async Task<ComercioSembrado> SembrarComercioAsync(
        PlanPrueba plan = PlanPrueba.Basico,
        string estadoComercio = "Activo",
        string estadoSuscripcion = "Activa",
        string? motivoSuspension = null,
        bool conSucursal = false)
    {
        await using var db = CreateDbContext();
        var planId = (int)plan;

        var comercio = await TestDataBuilder.Comercio()
            .ConPlan(planId)
            .ConEstado(estadoComercio)
            .CrearAsync(db);

        if (estadoComercio == "Suspendido" && motivoSuspension is not null)
        {
            comercio.MotivoSuspension = motivoSuspension;
            await db.SaveChangesAsync();
        }

        var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
        var suscripcion = new Suscripcion
        {
            ComercioId = comercio.Id,
            PlanId = planId,
            FechaInicio = hoy,
            FechaProximoCorte = hoy.AddDays(15),
            MontoCuota = plan switch
            {
                PlanPrueba.Basico => 50m,
                PlanPrueba.Intermedio => 200m,
                _ => 420m
            },
            EsProporcional = false,
            Estado = estadoSuscripcion
        };
        db.Suscripciones.Add(suscripcion);
        await db.SaveChangesAsync();

        int? sucursalId = null;
        if (conSucursal)
        {
            var sucursal = await TestDataBuilder.Sucursal().EnComercio(comercio.Id).CrearAsync(db);
            sucursalId = sucursal.Id;
        }

        return new ComercioSembrado(comercio.Id, suscripcion.Id, planId, sucursalId);
    }

    /// <summary>
    /// Siembra un usuario en el comercio (por ejemplo, para llenar el límite del plan o
    /// dejar un Dueño existente) con el constructor de usuarios de prueba.
    /// </summary>
    protected async Task<Usuario> SembrarUsuarioAsync(
        int comercioId, string rol, bool activo = true, string? email = null, int? sucursalId = null)
    {
        await using var db = CreateDbContext();
        var builder = TestDataBuilder.Usuario()
            .EnComercio(comercioId)
            .ConRol(rol)
            .ConEmail(email ?? $"{rol.ToLowerInvariant()}-{Guid.NewGuid():N}@test.com");

        if (sucursalId is not null) builder.EnSucursal(sucursalId.Value);
        if (!activo) builder.Inactivo();

        return await builder.CrearAsync(db);
    }

    /// <summary>Genera un correo único para el Dueño nuevo del alta.</summary>
    protected static string NuevoEmailDueno() => $"dueno-{Guid.NewGuid():N}@test.com";
}

/// <summary>Identificadores del comercio sembrado por <see cref="AltaDuenoIntegrationTestBase"/>.</summary>
public sealed record ComercioSembrado(int ComercioId, int SuscripcionId, int PlanId, int? SucursalId);
