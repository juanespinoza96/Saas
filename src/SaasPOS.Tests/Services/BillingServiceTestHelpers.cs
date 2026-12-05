using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Moq;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Infraestructura compartida para las pruebas de servicio de cobro (Tarea 3.8).
/// Crea un AppDbContext InMemory con filtros de tenant desactivados (SuperAdmin)
/// y un BillingService con dependencias simuladas.
/// </summary>
internal static class BillingServiceTestHelpers
{
    /// <summary>Mensualidades de los tres planes del ADR 002, indexadas por PlanId (1-3).</summary>
    public static readonly (int Id, string Nombre, decimal Precio, decimal CuotaMensual)[] PlanesAdr =
    [
        (1, "Básico", 350m, 50m),
        (2, "Intermedio", 750m, 200m),
        (3, "Empresarial", 1200m, 420m)
    ];

    /// <summary>
    /// Crea un contexto InMemory (nueva base por llamada) y un BillingService
    /// con mocks de auditoría, notificaciones, correo y blocklist de JTI.
    /// </summary>
    public static (AppDbContext db, BillingService service, Mock<IJtiBlocklist> jtiMock) CreateInMemory()
    {
        var tenantContextMock = new Mock<ITenantContext>();
        tenantContextMock.Setup(t => t.IsSuperAdmin).Returns(true);
        tenantContextMock.Setup(t => t.ComercioId).Returns((int?)null);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var db = new AppDbContext(options, tenantContextMock.Object);

        var jtiMock = new Mock<IJtiBlocklist>();
        var service = new BillingService(
            db,
            new Mock<IAuditService>().Object,
            new Mock<INotificationService>().Object,
            new Mock<IEmailService>().Object,
            jtiMock.Object,
            new Mock<ILogger<BillingService>>().Object);

        return (db, service, jtiMock);
    }

    /// <summary>Semilla un plan por Id con los valores del ADR 002.</summary>
    public static Plan SeedPlan(AppDbContext db, int planId)
    {
        var (id, nombre, precio, cuota) = PlanesAdr[planId - 1];
        var plan = new Plan
        {
            Id = id,
            Nombre = nombre,
            Precio = precio,
            CuotaMensual = cuota,
            LimiteUsuarios = 10,
            LimiteAtributos = 5,
            LimiteSucursales = 3
        };
        db.Planes.Add(plan);
        db.SaveChanges();
        return plan;
    }

    /// <summary>Semilla un comercio con estado y motivo de suspensión configurables.</summary>
    public static Comercio SeedComercio(
        AppDbContext db, int planId, string estado = "Activo", string? motivo = null, int id = 100)
    {
        var comercio = new Comercio
        {
            Id = id,
            Ruc = $"0990{id:D10}"[..13],
            RazonSocial = $"Comercio Test {id}",
            PlanId = planId,
            Estado = estado,
            MotivoSuspension = motivo,
            FechaRegistro = DateTime.UtcNow.AddDays(-30)
        };
        db.Comercios.Add(comercio);
        db.SaveChanges();
        return comercio;
    }

    /// <summary>Semilla una suscripción con los campos indicados.</summary>
    public static Suscripcion SeedSuscripcion(
        AppDbContext db, int comercioId, int planId, string estado,
        DateOnly fechaInicio, DateOnly proximoCorte, decimal montoCuota,
        bool esProporcional, DateOnly? ultimoPago = null, int id = 1)
    {
        var suscripcion = new Suscripcion
        {
            Id = id,
            ComercioId = comercioId,
            PlanId = planId,
            FechaInicio = fechaInicio,
            FechaProximoCorte = proximoCorte,
            MontoCuota = montoCuota,
            EsProporcional = esProporcional,
            Estado = estado,
            FechaUltimoPago = ultimoPago
        };
        db.Suscripciones.Add(suscripcion);
        db.SaveChanges();
        return suscripcion;
    }
}
