using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.DTOs;
using SaasPOS.Domain;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Pruebas del rechazo de pago de mensualidad sobre una suscripción en trial
/// (Tarea 3.8, punto 2): RegistrarPagoAsync lanza TRIAL_REQUIERE_CONVERSION
/// y no modifica la suscripción ni el comercio, en estados Trial y Trial_Expirado.
/// </summary>
public class PagoTrialRechazadoTests
{
    [Fact]
    public async Task RegistrarPago_SobreTrial_LanzaExcepcionYNoModificaNada()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 1);
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 200);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Trial",
                fechaInicio: hoy.AddDays(-10),
                proximoCorte: hoy.AddDays(5),
                montoCuota: 0m,
                esProporcional: false);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RegistrarPagoAsync(comercio.Id, new PagoDto(
                    MontoPagado: 50m, MetodoPago: "Transferencia",
                    Referencia: "REF-TRIAL-1", RegistradoPor: 1)));

            Assert.Equal("TRIAL_REQUIERE_CONVERSION", ex.Message);

            // La suscripción no cambió: sigue en Trial, sin cuota ni último pago
            var sinCambios = await db.Suscripciones.IgnoreQueryFilters()
                .FirstAsync(s => s.Id == suscripcion.Id);
            Assert.Equal("Trial", sinCambios.Estado);
            Assert.Equal(0m, sinCambios.MontoCuota);
            Assert.Null(sinCambios.FechaUltimoPago);
            Assert.Equal(hoy.AddDays(5), sinCambios.FechaProximoCorte);

            // El comercio sigue activo y sin motivo de suspensión
            var comercioActual = await db.Comercios.IgnoreQueryFilters()
                .FirstAsync(c => c.Id == comercio.Id);
            Assert.Equal("Activo", comercioActual.Estado);
            Assert.Null(comercioActual.MotivoSuspension);

            // No se registró ningún pago
            var pagos = await db.PagosComercio.IgnoreQueryFilters()
                .Where(p => p.ComercioId == comercio.Id).ToListAsync();
            Assert.Empty(pagos);
        }
    }

    [Fact]
    public async Task RegistrarPago_SobreTrialExpirado_LanzaExcepcionYNoModificaNada()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 2);
            // Comercio suspendido por trial expirado, como lo deja ProcesarTrialsAsync
            var comercio = BillingServiceTestHelpers.SeedComercio(
                db, plan.Id, estado: "Suspendido",
                motivo: MotivosSuspension.TrialExpirado, id: 201);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Trial_Expirado",
                fechaInicio: hoy.AddDays(-20),
                proximoCorte: hoy.AddDays(-5),
                montoCuota: 0m,
                esProporcional: false);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RegistrarPagoAsync(comercio.Id, new PagoDto(
                    MontoPagado: 200m, MetodoPago: "Efectivo",
                    Referencia: null, RegistradoPor: 1)));

            Assert.Equal("TRIAL_REQUIERE_CONVERSION", ex.Message);

            // La suscripción sigue en Trial_Expirado sin cambios
            var sinCambios = await db.Suscripciones.IgnoreQueryFilters()
                .FirstAsync(s => s.Id == suscripcion.Id);
            Assert.Equal("Trial_Expirado", sinCambios.Estado);
            Assert.Null(sinCambios.FechaUltimoPago);

            // El comercio sigue suspendido por el mismo motivo
            var comercioActual = await db.Comercios.IgnoreQueryFilters()
                .FirstAsync(c => c.Id == comercio.Id);
            Assert.Equal("Suspendido", comercioActual.Estado);
            Assert.Equal(MotivosSuspension.TrialExpirado, comercioActual.MotivoSuspension);

            // No se registró ningún pago
            var pagos = await db.PagosComercio.IgnoreQueryFilters()
                .Where(p => p.ComercioId == comercio.Id).ToListAsync();
            Assert.Empty(pagos);
        }
    }
}
