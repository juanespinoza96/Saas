using FsCheck;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.Helpers;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;
using SaasPOS.Tests.Services;

namespace SaasPOS.Tests.Properties;

// Feature: cobro-licencia-mensualidad-y-suspension, Tarea 3.8, punto 4

/// <summary>
/// Property-based test: un pago de mensualidad registrado antes del día de corte
/// nunca deja la suscripción "En mora" ni suspende el comercio ese día al correr
/// ProcesarCortesDiariosAsync.
/// **Validates: Requirements 19.5, 19.6**
/// </summary>
public class PagoAntesDeCortePropertyTests
{
    /// <summary>
    /// Para cualquier plan (Básico/Intermedio/Empresarial) y cualquier corte vigente
    /// (de 0 a 27 días en el futuro, 0 = el corte es hoy), registrar el pago ese día
    /// y correr el corte diario deja la suscripción en Activa o Por vencer (nunca
    /// En mora ni Suspendido) y el comercio Activo sin motivo de suspensión.
    /// **Validates: Requirements 19.5, 19.6**
    /// </summary>
    [Property(MaxTest = 100)]
    public Property PagoRegistradoAntesDelCorte_NuncaDejaEnMoraNiSuspendeEseDia(
        PositiveInt planGen, PositiveInt diasGen)
    {
        // Plan válido entre 1 y 3; corte vigente entre hoy y hoy+27
        var planId = (planGen.Get % 3) + 1;
        var diasHastaCorte = diasGen.Get % 28;

        var (db, service, jtiMock) = BillingServiceTestHelpers.CreateInMemory();
        using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, planId);
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 600);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var corteVigente = hoy.AddDays(diasHastaCorte);

            BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Activa",
                fechaInicio: hoy.AddDays(-15),
                proximoCorte: corteVigente,
                montoCuota: plan.CuotaMensual,
                esProporcional: false);

            // Pago del día (antes o el mismo día del corte)
            var pagoOk = service.RegistrarPagoAsync(comercio.Id, new PagoDto(
                MontoPagado: plan.CuotaMensual,
                MetodoPago: "Transferencia",
                Referencia: "REF-PBC",
                RegistradoPor: 1)).GetAwaiter().GetResult();

            // Corte diario corrido ese mismo día
            service.ProcesarCortesDiariosAsync(DateTime.UtcNow).GetAwaiter().GetResult();

            var suscripcion = db.Suscripciones.IgnoreQueryFilters()
                .First(s => s.ComercioId == comercio.Id);
            var comercioActual = db.Comercios.IgnoreQueryFilters()
                .First(c => c.Id == comercio.Id);

            var sinMora = suscripcion.Estado != "En mora" && suscripcion.Estado != "Suspendido";
            var fechaUltimoPago = suscripcion.FechaUltimoPago == hoy;
            var comercioActivo = comercioActual.Estado == "Activo"
                && comercioActual.MotivoSuspension is null;
            var sinBloqueoSesiones = !jtiMock.Invocations.Any(i =>
                i.Method.Name == nameof(SaasPOS.Application.Interfaces.IJtiBlocklist.BlockAllForComercio));

            // El pago del día puede ocurrir antes del corte o el mismo día del corte (días 0):
            // en ambos casos la suscripción nunca queda en mora ni el comercio suspendido
            return (pagoOk && sinMora && fechaUltimoPago && comercioActivo && sinBloqueoSesiones)
                .ToProperty();
        }
    }
}
