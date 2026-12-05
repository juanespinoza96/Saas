using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.Helpers;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Pruebas del ciclo de cobro en las fechas del informe (Tarea 3.8, punto 1):
/// inicios el 20 y 25 de noviembre y los días 2 y 3 de un mes, con las
/// mensualidades de los tres planes del ADR 002 (50/200/420).
/// Verifica cuota proporcional, corte el día 3 y EsProporcional.
/// </summary>
public class CicloCobroFechasInformeTests
{
    // ── Puro: CicloCobro.Calcular en las fechas del informe ───────────────────

    [Theory]
    [InlineData(50, "21.67")]
    [InlineData(200, "86.67")]
    [InlineData(420, "182.00")]
    public void Calcular_Inicio20Noviembre_CuotaProporcionalYCorte3Diciembre(
        decimal mensualidad, string cuotaEsperada)
    {
        // 20-nov: noviembre tiene 30 días y faltan 13 hasta el corte del 3-dic.
        var resultado = CicloCobro.Calcular(mensualidad, new DateOnly(2025, 11, 20));

        Assert.Equal(decimal.Parse(cuotaEsperada,
            System.Globalization.CultureInfo.InvariantCulture), resultado.Cuota);
        Assert.Equal(new DateOnly(2025, 12, 3), resultado.ProximoCorte);
        Assert.True(resultado.EsProporcional);
    }

    [Theory]
    [InlineData(50, "13.33")]
    [InlineData(200, "53.33")]
    [InlineData(420, "112.00")]
    public void Calcular_Inicio25Noviembre_CuotaProporcionalYCorte3Diciembre(
        decimal mensualidad, string cuotaEsperada)
    {
        // 25-nov: faltan 8 días hasta el 3-dic (valores del ADR 002).
        var resultado = CicloCobro.Calcular(mensualidad, new DateOnly(2025, 11, 25));

        Assert.Equal(decimal.Parse(cuotaEsperada,
            System.Globalization.CultureInfo.InvariantCulture), resultado.Cuota);
        Assert.Equal(new DateOnly(2025, 12, 3), resultado.ProximoCorte);
        Assert.True(resultado.EsProporcional);
    }

    [Theory]
    [InlineData(50, "1.61")]
    [InlineData(200, "6.45")]
    [InlineData(420, "13.55")]
    public void Calcular_InicioDia2_CobraUnDiaHastaCorteMismoMes(
        decimal mensualidad, string cuotaEsperada)
    {
        // 2-ene (31 días): falta 1 día hasta el corte del 3-ene.
        var resultado = CicloCobro.Calcular(mensualidad, new DateOnly(2026, 1, 2));

        Assert.Equal(decimal.Parse(cuotaEsperada,
            System.Globalization.CultureInfo.InvariantCulture), resultado.Cuota);
        Assert.Equal(new DateOnly(2026, 1, 3), resultado.ProximoCorte);
        Assert.True(resultado.EsProporcional);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(200)]
    [InlineData(420)]
    public void Calcular_InicioDia3_CobraMensualidadCompleta(decimal mensualidad)
    {
        // 3-ene: día de corte, cuota completa y no proporcional.
        var resultado = CicloCobro.Calcular(mensualidad, new DateOnly(2026, 1, 3));

        Assert.Equal(mensualidad, resultado.Cuota);
        Assert.Equal(new DateOnly(2026, 2, 3), resultado.ProximoCorte);
        Assert.False(resultado.EsProporcional);
    }

    // ── Servicio: contratación en las fechas del informe ─────────────────────

    [Fact]
    public async Task ContratarPlan_25Noviembre_PersisteCuotaProporcionalYCorte()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 2); // Intermedio, 200
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id);

            // Contratación el 25-nov según el informe
            var suscripcion = await service.ContratarPlanAsync(
                comercio.Id, plan.Id, new DateTime(2025, 11, 25));

            Assert.Equal(53.33m, suscripcion.MontoCuota);
            Assert.True(suscripcion.EsProporcional);
            Assert.Equal(new DateOnly(2025, 12, 3), suscripcion.FechaProximoCorte);
            Assert.Equal("Activa", suscripcion.Estado);

            // Verificación desde la base
            var guardada = await db.Suscripciones
                .IgnoreQueryFilters()
                .FirstAsync(s => s.ComercioId == comercio.Id);
            Assert.Equal(53.33m, guardada.MontoCuota);
            Assert.Equal(new DateOnly(2025, 12, 3), guardada.FechaProximoCorte);
        }
    }

    [Fact]
    public async Task ContratarPlan_Dia3_PersisteCuotaCompletaSinProporcionalidad()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 1); // Básico, 50
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 101);

            var suscripcion = await service.ContratarPlanAsync(
                comercio.Id, plan.Id, new DateTime(2026, 1, 3));

            Assert.Equal(50m, suscripcion.MontoCuota);
            Assert.False(suscripcion.EsProporcional);
            Assert.Equal(new DateOnly(2026, 2, 3), suscripcion.FechaProximoCorte);
        }
    }

    [Fact]
    public async Task ContratarPlan_20Noviembre_PersisteCuotaProporcional()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 3); // Empresarial, 420
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 102);

            var suscripcion = await service.ContratarPlanAsync(
                comercio.Id, plan.Id, new DateTime(2025, 11, 20));

            // 420/30 × 13 días = 182.00
            Assert.Equal(182.00m, suscripcion.MontoCuota);
            Assert.True(suscripcion.EsProporcional);
            Assert.Equal(new DateOnly(2025, 12, 3), suscripcion.FechaProximoCorte);
        }
    }

    [Fact]
    public async Task CalcularCuotaProporcional_Dia2DeMes_CobraUnDiaDelMes()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            // 50 / 31 días × 1 día = 1.61
            var cuota = service.CalcularCuotaProporcional(50m, new DateTime(2026, 1, 2));
            Assert.Equal(1.61m, cuota);
        }
    }
}
