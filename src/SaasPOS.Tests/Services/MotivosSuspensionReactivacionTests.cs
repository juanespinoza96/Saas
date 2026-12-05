using Microsoft.EntityFrameworkCore;
using Moq;
using SaasPOS.Application.DTOs;
using SaasPOS.Domain;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Pruebas de los tres motivos de suspensión (Tarea 3.8, punto 5):
/// la reactivación por pago ocurre SOLO con Mora; con Administrativa
/// (o motivo vacío) el pago se registra sin reactivar; con TrialExpirado
/// el pago se rechaza porque el trial requiere conversión.
/// </summary>
public class MotivosSuspensionReactivacionTests
{
    private static PagoDto Pago(string referencia) => new(
        MontoPagado: 200m, MetodoPago: "Transferencia",
        Referencia: referencia, RegistradoPor: 1);

    [Fact]
    public async Task RegistrarPago_MotivoMora_ReactivaComercio()
    {
        var (db, service, jtiMock) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 2);
            var comercio = BillingServiceTestHelpers.SeedComercio(
                db, plan.Id, estado: "Suspendido",
                motivo: MotivosSuspension.Mora, id: 400);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Suspendido",
                fechaInicio: hoy.AddMonths(-2),
                proximoCorte: hoy.AddDays(-10),
                montoCuota: 200m,
                esProporcional: false);

            var resultado = await service.RegistrarPagoAsync(comercio.Id, Pago("REF-MORA-1"));
            Assert.True(resultado);

            // Con Mora el pago reactiva el comercio y limpia el motivo
            var comercioActual = await db.Comercios.IgnoreQueryFilters()
                .FirstAsync(c => c.Id == comercio.Id);
            Assert.Equal("Activo", comercioActual.Estado);
            Assert.Null(comercioActual.MotivoSuspension);

            var suscripcionActual = await db.Suscripciones.IgnoreQueryFilters()
                .FirstAsync(s => s.Id == suscripcion.Id);
            Assert.Equal("Activa", suscripcionActual.Estado);

            // No se invalidan sesiones (no hubo bloqueo masivo)
            jtiMock.Verify(b => b.BlockAllForComercio(It.IsAny<int>()), Times.Never);
        }
    }

    [Fact]
    public async Task RegistrarPago_MotivoAdministrativa_RegistraPagoSinReactivar()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 2);
            var comercio = BillingServiceTestHelpers.SeedComercio(
                db, plan.Id, estado: "Suspendido",
                motivo: MotivosSuspension.Administrativa, id: 401);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Suspendido",
                fechaInicio: hoy.AddMonths(-2),
                proximoCorte: hoy.AddDays(-10),
                montoCuota: 200m,
                esProporcional: false);

            // El pago se registra (no lanza)
            var resultado = await service.RegistrarPagoAsync(comercio.Id, Pago("REF-ADMIN-1"));
            Assert.True(resultado);

            // El pago quedó registrado como mensualidad
            var pagos = await db.PagosComercio.IgnoreQueryFilters()
                .Where(p => p.ComercioId == comercio.Id).ToListAsync();
            Assert.Single(pagos);
            Assert.Equal(TiposPago.Mensualidad, pagos[0].Tipo);

            // Pero el comercio NO se reactiva: sigue suspendido por el mismo motivo
            var comercioActual = await db.Comercios.IgnoreQueryFilters()
                .FirstAsync(c => c.Id == comercio.Id);
            Assert.Equal("Suspendido", comercioActual.Estado);
            Assert.Equal(MotivosSuspension.Administrativa, comercioActual.MotivoSuspension);

            // La suscripción sí pasa a Activa (el pago surte efecto en el ciclo)
            var suscripcionActual = await db.Suscripciones.IgnoreQueryFilters()
                .FirstAsync(s => s.Id == suscripcion.Id);
            Assert.Equal("Activa", suscripcionActual.Estado);
        }
    }

    [Fact]
    public async Task RegistrarPago_MotivoVacio_FailSafeSinReactivar()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 1);
            // Comercio suspendido sin motivo (fail-safe): el pago no reactiva
            var comercio = BillingServiceTestHelpers.SeedComercio(
                db, plan.Id, estado: "Suspendido", motivo: "", id: 402);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Suspendido",
                fechaInicio: hoy.AddMonths(-2),
                proximoCorte: hoy.AddDays(-10),
                montoCuota: 50m,
                esProporcional: false);

            var resultado = await service.RegistrarPagoAsync(comercio.Id, Pago("REF-VACIO-1"));
            Assert.True(resultado);

            var pagos = await db.PagosComercio.IgnoreQueryFilters()
                .Where(p => p.ComercioId == comercio.Id).ToListAsync();
            Assert.Single(pagos);

            var comercioActual = await db.Comercios.IgnoreQueryFilters()
                .FirstAsync(c => c.Id == comercio.Id);
            Assert.Equal("Suspendido", comercioActual.Estado);
            Assert.Equal("", comercioActual.MotivoSuspension);
        }
    }

    [Fact]
    public async Task RegistrarPago_MotivoTrialExpirado_SeRechazaRequiereConversion()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 1);
            var comercio = BillingServiceTestHelpers.SeedComercio(
                db, plan.Id, estado: "Suspendido",
                motivo: MotivosSuspension.TrialExpirado, id: 403);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            // La suscripción sigue en Trial_Expirado: el pago debe rechazarse
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Trial_Expirado",
                fechaInicio: hoy.AddDays(-20),
                proximoCorte: hoy.AddDays(-5),
                montoCuota: 0m,
                esProporcional: false);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RegistrarPagoAsync(comercio.Id, Pago("REF-TRIAL-EXP-1")));
            Assert.Equal("TRIAL_REQUIERE_CONVERSION", ex.Message);

            // Sin cambios en suscripción y comercio, y sin pagos registrados
            var suscripcionActual = await db.Suscripciones.IgnoreQueryFilters()
                .FirstAsync(s => s.Id == suscripcion.Id);
            Assert.Equal("Trial_Expirado", suscripcionActual.Estado);
            Assert.Null(suscripcionActual.FechaUltimoPago);

            var comercioActual = await db.Comercios.IgnoreQueryFilters()
                .FirstAsync(c => c.Id == comercio.Id);
            Assert.Equal("Suspendido", comercioActual.Estado);
            Assert.Equal(MotivosSuspension.TrialExpirado, comercioActual.MotivoSuspension);

            var pagos = await db.PagosComercio.IgnoreQueryFilters()
                .Where(p => p.ComercioId == comercio.Id).ToListAsync();
            Assert.Empty(pagos);
        }
    }
}
