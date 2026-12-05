using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.Helpers;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Pruebas de la restauración de la cuota tras el primer pago de mensualidad
/// (Tarea 3.8, punto 3): MontoCuota vuelve a Plan.CuotaMensual,
/// EsProporcional pasa a false y el corte queda en un día 3 posterior
/// a max(hoy, FechaProximoCorte).
/// </summary>
public class RestauracionCuotaTrasPagoTests
{
    [Fact]
    public async Task RegistrarPago_RestauraCuotaCompletaDelPlan()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 2); // Intermedio, 200
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 300);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);

            // Suscripción recién convertida: cuota proporcional de 25-nov (53.33)
            // con corte en el próximo día 3 a partir de hoy
            var corteAnterior = CicloCobro.ProximoCorteDesde(hoy);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Activa",
                fechaInicio: hoy,
                proximoCorte: corteAnterior,
                montoCuota: 53.33m,
                esProporcional: true);

            var resultado = await service.RegistrarPagoAsync(comercio.Id, new PagoDto(
                MontoPagado: 53.33m, MetodoPago: "Transferencia",
                Referencia: "REF-RESTAURACION-1", RegistradoPor: 1));

            Assert.True(resultado);

            var actualizada = await db.Suscripciones.IgnoreQueryFilters()
                .FirstAsync(s => s.Id == suscripcion.Id);

            // La cuota vuelve a la mensualidad completa del plan y deja de ser proporcional
            Assert.Equal(plan.CuotaMensual, actualizada.MontoCuota);
            Assert.Equal(200m, actualizada.MontoCuota);
            Assert.False(actualizada.EsProporcional);
            Assert.Equal("Activa", actualizada.Estado);
            Assert.Equal(hoy, actualizada.FechaUltimoPago);

            // Nuevo corte: primer día 3 posterior a max(hoy, corteAnterior)
            var baseCorte = hoy > corteAnterior ? hoy : corteAnterior;
            var corteEsperado = CicloCobro.ProximoCorteDesde(baseCorte);
            Assert.Equal(corteEsperado, actualizada.FechaProximoCorte);
            Assert.Equal(CicloCobro.DiaCorte, actualizada.FechaProximoCorte.Day);
            Assert.True(actualizada.FechaProximoCorte > baseCorte);
        }
    }

    [Fact]
    public async Task RegistrarPago_ConCorteVencido_MueveCorteADia3PosteriorAHoy()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 3); // Empresarial, 420
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 301);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);

            // Suscripción con corte ya vencido (hace 5 días) y cuota proporcional vieja
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "En mora",
                fechaInicio: hoy.AddMonths(-1),
                proximoCorte: hoy.AddDays(-5),
                montoCuota: 112.00m,
                esProporcional: true);

            await service.RegistrarPagoAsync(comercio.Id, new PagoDto(
                MontoPagado: 112.00m, MetodoPago: "Tarjeta",
                Referencia: "TXN-REST-2", RegistradoPor: 1));

            var actualizada = await db.Suscripciones.IgnoreQueryFilters()
                .FirstAsync(s => s.Id == suscripcion.Id);

            // El corte se recoloca en un día 3 posterior a hoy (el corte viejo ya pasó)
            Assert.Equal(420m, actualizada.MontoCuota);
            Assert.False(actualizada.EsProporcional);
            Assert.Equal("Activa", actualizada.Estado);
            Assert.Equal(CicloCobro.DiaCorte, actualizada.FechaProximoCorte.Day);
            Assert.True(actualizada.FechaProximoCorte > hoy);
            Assert.Equal(CicloCobro.ProximoCorteDesde(hoy), actualizada.FechaProximoCorte);
        }
    }
}
