using Microsoft.EntityFrameworkCore;
using Moq;
using SaasPOS.Application.Helpers;
using SaasPOS.Domain;
using SaasPOS.Domain.Entities;

namespace SaasPOS.Tests.Services;

/// <summary>
/// Pruebas de licencia (Tarea 3.8, puntos 6 y 7):
/// - Licencia duplicada rechazada con LICENCIA_YA_PAGADA.
/// - Un comercio sin pago de licencia no queda suspendido ni bloqueado por esa
///   causa al correr ProcesarCortesDiariosAsync, y el resumen de cobro muestra
///   la licencia pendiente.
/// </summary>
public class LicenciaDuplicadaYPendienteTests
{
    [Fact]
    public async Task RegistrarLicencia_CuandoYaExiste_LanzaLicenciaYaPagada()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 1);
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 500);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Activa",
                fechaInicio: hoy,
                proximoCorte: CicloCobro.ProximoCorteDesde(hoy),
                montoCuota: 50m,
                esProporcional: false);

            // Pago de licencia ya registrado (licencia del plan Básico: 350)
            db.PagosComercio.Add(new PagoComercio
            {
                ComercioId = comercio.Id,
                SuscripcionId = suscripcion.Id,
                MontoPagado = plan.Precio,
                FechaPago = hoy.AddDays(-1),
                MetodoPago = "Transferencia",
                Referencia = "REF-LIC-EXISTENTE",
                RegistradoPor = 1,
                Tipo = TiposPago.Licencia,
                PlanId = plan.Id
            });
            await db.SaveChangesAsync();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RegistrarLicenciaAsync(comercio.Id, "Efectivo", "REF-DUP", 1));

            Assert.Equal("LICENCIA_YA_PAGADA", ex.Message);

            // Sigue habiendo exactamente una licencia
            var licencias = await db.PagosComercio.IgnoreQueryFilters()
                .Where(p => p.ComercioId == comercio.Id && p.Tipo == TiposPago.Licencia)
                .ToListAsync();
            Assert.Single(licencias);
        }
    }

    [Fact]
    public async Task RegistrarLicencia_PrimeraVez_RegistraPagoConPrecioDelPlan()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 2);
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 501);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Activa",
                fechaInicio: hoy,
                proximoCorte: CicloCobro.ProximoCorteDesde(hoy),
                montoCuota: 200m,
                esProporcional: true);

            var pago = await service.RegistrarLicenciaAsync(comercio.Id, "Transferencia", "REF-LIC-OK", 1);

            // Monto = Precio (licencia) del plan vigente, no la mensualidad
            Assert.Equal(plan.Precio, pago.MontoPagado);
            Assert.Equal(750m, pago.MontoPagado);
            Assert.Equal(TiposPago.Licencia, pago.Tipo);
            Assert.Equal(plan.Id, pago.PlanId);

            // Una segunda llamada queda rechazada
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RegistrarLicenciaAsync(comercio.Id, "Efectivo", "REF-LIC-DUP", 1));
            Assert.Equal("LICENCIA_YA_PAGADA", ex.Message);
        }
    }

    [Fact]
    public async Task ComercioSinLicencia_NoQuedaSuspendidoPorEsaCausa()
    {
        var (db, service, jtiMock) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 1);
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 502);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            // Suscripción activa con corte en el futuro: solo falta la licencia
            BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Activa",
                fechaInicio: hoy,
                proximoCorte: CicloCobro.ProximoCorteDesde(hoy),
                montoCuota: 50m,
                esProporcional: true);

            // Correr el corte diario: no debe suspender ni bloquear por licencia pendiente
            await service.ProcesarCortesDiariosAsync(DateTime.UtcNow);

            var comercioActual = await db.Comercios.IgnoreQueryFilters()
                .FirstAsync(c => c.Id == comercio.Id);
            Assert.Equal("Activo", comercioActual.Estado);
            Assert.Null(comercioActual.MotivoSuspension);

            // No se invalidaron sesiones del comercio
            jtiMock.Verify(b => b.BlockAllForComercio(comercio.Id), Times.Never);

            // El resumen de cobro muestra la licencia pendiente
            var resumen = await service.ObtenerResumenCobroAsync(comercio.Id);
            Assert.NotNull(resumen);
            Assert.False(resumen!.LicenciaPagada);
            Assert.Equal(plan.Precio, resumen.LicenciaMonto);
            Assert.Null(resumen.LicenciaFechaPago);
            Assert.Equal("Activo", resumen.ComercioEstado);
            Assert.Null(resumen.MotivoSuspension);
        }
    }

    [Fact]
    public async Task ComercioSinLicencia_ResumenMuestraMensualidadYCorte()
    {
        var (db, service, _) = BillingServiceTestHelpers.CreateInMemory();
        await using (db)
        {
            var plan = BillingServiceTestHelpers.SeedPlan(db, 3);
            var comercio = BillingServiceTestHelpers.SeedComercio(db, plan.Id, id: 503);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
            var corte = CicloCobro.ProximoCorteDesde(hoy);
            var suscripcion = BillingServiceTestHelpers.SeedSuscripcion(
                db, comercio.Id, plan.Id, "Activa",
                fechaInicio: hoy,
                proximoCorte: corte,
                montoCuota: 420m,
                esProporcional: false);

            var resumen = await service.ObtenerResumenCobroAsync(comercio.Id);

            Assert.NotNull(resumen);
            // Licencia pendiente con el precio del plan Empresarial
            Assert.False(resumen!.LicenciaPagada);
            Assert.Equal(1200m, resumen.LicenciaMonto);
            // Mensualidad y corte de la suscripción vigente
            Assert.Equal(420m, resumen.CuotaMensual);
            Assert.Equal("Activa", resumen.CuotaEstado);
            Assert.Equal(420m, resumen.CuotaMonto);
            Assert.False(resumen.CuotaEsProporcional);
            Assert.Equal(corte, resumen.ProximoCorte);

            // Tras pagar la licencia, el resumen la refleja como pagada
            await service.RegistrarLicenciaAsync(comercio.Id, "Transferencia", "REF-LIC-RES", 1);
            var resumenPost = await service.ObtenerResumenCobroAsync(comercio.Id);
            Assert.True(resumenPost!.LicenciaPagada);
            Assert.Equal(plan.Precio, resumenPost.LicenciaMonto);
            Assert.NotNull(resumenPost.LicenciaFechaPago);
        }
    }
}
