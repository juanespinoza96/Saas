using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Domain;
using SaasPOS.Domain.Entities;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Admin;

/// <summary>
/// Pruebas de integración (Testcontainers) de los endpoints de cobro del Admin:
/// alta atómica, pago sobre trial, licencia, resumen de cobro, conversión y cambio de plan.
/// Spec cobro-licencia-mensualidad-y-suspension, tarea 4.7 (requisitos 2, 3, 5 y 11).
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Admin")]
public class CobroLicenciaEndpointsTests : IntegrationTestBase
{
    public CobroLicenciaEndpointsTests(PostgresFixture fixture) : base(fixture) { }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await CleanDatabaseAsync();
        await SeedPlansAsync();
        await SeedSuperAdminAsync();
        AuthenticateAs(999, 0, "SuperAdmin");
    }

    /// <summary>Planes con licencia (Precio) y mensualidad (CuotaMensual) del modelo nuevo.</summary>
    private async Task SeedPlansAsync()
    {
        await using var db = CreateDbContext();
        db.Planes.AddRange(
            new Plan { Id = 1, Nombre = "Básico", Precio = 350m, CuotaMensual = 50m, LimiteUsuarios = 2, LimiteAtributos = 2, LimiteSucursales = 1 },
            new Plan { Id = 2, Nombre = "Intermedio", Precio = 750m, CuotaMensual = 200m, LimiteUsuarios = 3, LimiteAtributos = 5, LimiteSucursales = 0 },
            new Plan { Id = 3, Nombre = "Empresarial", Precio = 1200m, CuotaMensual = 420m, LimiteUsuarios = 0, LimiteAtributos = 0, LimiteSucursales = 0 });
        await db.SaveChangesAsync();
    }

    private static string NuevoRuc() => $"09{Guid.NewGuid().ToString("N")[..11]}";

    /// <summary>Crea un comercio con una suscripción en el estado indicado.</summary>
    private async Task<(Comercio Comercio, Suscripcion Suscripcion)> CrearComercioConSuscripcionAsync(
        string estadoSuscripcion, int planId = 1, decimal montoCuota = 50m)
    {
        await using var db = CreateDbContext();
        var comercio = await TestDataBuilder.Comercio().ConPlan(planId).CrearAsync(db);
        var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
        var suscripcion = new Suscripcion
        {
            ComercioId = comercio.Id,
            PlanId = planId,
            FechaInicio = hoy,
            FechaProximoCorte = hoy.AddDays(15),
            MontoCuota = montoCuota,
            EsProporcional = false,
            Estado = estadoSuscripcion
        };
        db.Suscripciones.Add(suscripcion);
        await db.SaveChangesAsync();
        return (comercio, suscripcion);
    }

    // ───────────────────────── Alta atómica y sin duplicados ─────────────────────────

    [DockerAvailableFact]
    public async Task Alta_ConLicencia_CreaComercioSuscripcionYLicenciaUnaSolaVez()
    {
        var ruc = NuevoRuc();
        var request = new
        {
            ruc,
            razonSocial = "Alta Atómica SA",
            planId = 2,
            licencia = new { metodoPago = "Transferencia", referencia = "REF-1" }
        };

        var response = await Client.PostAsJsonAsync("/api/admin/comercios", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await using var db = CreateDbContext();
        var comercio = await db.Comercios.IgnoreQueryFilters().SingleAsync(c => c.Ruc == ruc);

        // Suscripción creada en el alta, con corte el siguiente día 3 y cuota con la mensualidad
        var suscripcion = await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.ComercioId == comercio.Id);
        var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal("Activa", suscripcion.Estado);
        Assert.Equal(2, suscripcion.PlanId);
        Assert.Equal(3, suscripcion.FechaProximoCorte.Day);
        Assert.True(suscripcion.FechaProximoCorte > hoy);
        Assert.InRange(suscripcion.MontoCuota, 0m, 200m);
        Assert.Equal(hoy.Day != 3, suscripcion.EsProporcional);

        // Una sola licencia, con el Precio del plan, y ningún otro pago
        var pago = await db.PagosComercio.IgnoreQueryFilters().SingleAsync(p => p.ComercioId == comercio.Id);
        Assert.Equal(TiposPago.Licencia, pago.Tipo);
        Assert.Equal(750m, pago.MontoPagado);
        Assert.Equal(2, pago.PlanId);

        // Configuración por defecto creada
        Assert.True(await db.ConfiguracionesComercio.IgnoreQueryFilters().AnyAsync(c => c.ComercioId == comercio.Id));
    }

    [DockerAvailableFact]
    public async Task Alta_RucDuplicado_Devuelve409YNoCreaOtraSuscripcion()
    {
        var ruc = NuevoRuc();
        var request = new { ruc, razonSocial = "Duplicado SA", planId = 1 };

        var primera = await Client.PostAsJsonAsync("/api/admin/comercios", request);
        var segunda = await Client.PostAsJsonAsync("/api/admin/comercios", request);

        Assert.Equal(HttpStatusCode.Created, primera.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, segunda.StatusCode);
        var body = await segunda.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("RUC_DUPLICATE", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        var comercios = await db.Comercios.IgnoreQueryFilters().Where(c => c.Ruc == ruc).ToListAsync();
        Assert.Single(comercios);
        Assert.Equal(1, await db.Suscripciones.IgnoreQueryFilters().CountAsync(s => s.ComercioId == comercios[0].Id));
        // Sin bloque Licencia no se registra ningún pago
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercios[0].Id));
    }

    [DockerAvailableFact]
    public async Task Alta_SiFallaLaLicencia_NoPersisteNadaDelComercio()
    {
        var ruc = NuevoRuc();
        // Método de pago de 101 caracteres: no pertenece a la lista cerrada de MetodosPago,
        // se rechaza con 400 antes de abrir la transacción del alta
        var request = new
        {
            ruc,
            razonSocial = "Rollback SA",
            planId = 1,
            licencia = new { metodoPago = new string('x', 101) }
        };

        var response = await Client.PostAsJsonAsync("/api/admin/comercios", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var cuerpo = await response.Content.ReadAsStringAsync();
        Assert.Contains("METODO_PAGO_INVALIDO", cuerpo);

        // La validación previa deja la base sin comercio, configuración, suscripción ni pagos de ese RUC
        await using var db = CreateDbContext();
        Assert.False(await db.Comercios.IgnoreQueryFilters().AnyAsync(c => c.Ruc == ruc));
        // Solo existen el comercio del sistema (SuperAdmin) y su sucursal: ninguna suscripción ni pago
        Assert.Equal(0, await db.Suscripciones.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync());
        Assert.Equal(1, await db.Comercios.IgnoreQueryFilters().CountAsync());
    }

    // ───────────────────────── Pago sobre un trial ─────────────────────────

    [DockerAvailableFact]
    public Task PagoSobreTrial_Devuelve409YNoModificaNada() => VerificarPagoRechazadoAsync("Trial");

    [DockerAvailableFact]
    public Task PagoSobreTrialExpirado_Devuelve409YNoModificaNada() => VerificarPagoRechazadoAsync("Trial_Expirado");

    private async Task VerificarPagoRechazadoAsync(string estado)
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync(estado);

        var response = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/pagos",
            new { montoPagado = 50m, metodoPago = "Efectivo", referencia = (string?)null, registradoPor = 999 });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("TRIAL_REQUIERE_CONVERSION", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
        var despues = await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.Id == suscripcion.Id);
        Assert.Equal(estado, despues.Estado);
        Assert.Equal(suscripcion.FechaProximoCorte, despues.FechaProximoCorte);
        Assert.Equal(suscripcion.MontoCuota, despues.MontoCuota);
        var comercioDespues = await db.Comercios.IgnoreQueryFilters().SingleAsync(c => c.Id == comercio.Id);
        Assert.Equal("Activo", comercioDespues.Estado);
    }

    // ───────────────────────── Licencia ─────────────────────────

    [DockerAvailableFact]
    public async Task Licencia_Duplicada_Devuelve409YDejaUnSoloPago()
    {
        var (comercio, _) = await CrearComercioConSuscripcionAsync("Activa", planId: 1);
        var request = new { metodoPago = "Efectivo", referencia = "L-1" };

        var primera = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/licencia", request);
        var segunda = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/licencia", request);

        Assert.Equal(HttpStatusCode.OK, primera.StatusCode);
        var pagoJson = await primera.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(TiposPago.Licencia, pagoJson.GetProperty("tipo").GetString());
        Assert.Equal(350m, pagoJson.GetProperty("montoPagado").GetDecimal());

        Assert.Equal(HttpStatusCode.Conflict, segunda.StatusCode);
        var body = await segunda.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("LICENCIA_YA_PAGADA", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        Assert.Equal(1, await db.PagosComercio.IgnoreQueryFilters()
            .CountAsync(p => p.ComercioId == comercio.Id && p.Tipo == TiposPago.Licencia));
    }

    [DockerAvailableFact]
    public async Task Licencia_ComercioInexistente_Devuelve404()
    {
        var response = await Client.PostAsJsonAsync("/api/admin/comercios/987654/licencia",
            new { metodoPago = "Efectivo" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("COMERCIO_NOT_FOUND", body.GetProperty("code").GetString());
    }

    // ───────────────────────── Conversión que no aplica ─────────────────────────

    [DockerAvailableFact]
    public async Task Convertir_SuscripcionQueNoEsTrial_Devuelve400ConversionNoAplica()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Activa", planId: 1);

        var response = await Client.PostAsJsonAsync($"/api/admin/trials/{suscripcion.Id}/convertir",
            new { planId = 2 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("CONVERSION_NO_APLICA", body.GetProperty("code").GetString());

        // No cambia el plan ni la cuota ni se registra ningún pago
        await using var db = CreateDbContext();
        var despues = await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.Id == suscripcion.Id);
        Assert.Equal(1, despues.PlanId);
        Assert.Equal(suscripcion.MontoCuota, despues.MontoCuota);
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
    }

    // ───────────────────── Método de pago: lista cerrada (tarea 9.5) ─────────────────────

    [DockerAvailableFact]
    public async Task Alta_ConMetodoPagoInvalido_Devuelve400YNoPersisteNada()
    {
        var ruc = NuevoRuc();
        var response = await Client.PostAsJsonAsync("/api/admin/comercios", new
        {
            ruc,
            razonSocial = "Método Inválido SA",
            planId = 1,
            licencia = new { metodoPago = "Bitcoin" }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("METODO_PAGO_INVALIDO", body.GetProperty("code").GetString());

        // Ni comercio, ni suscripción, ni pago
        await using var db = CreateDbContext();
        Assert.False(await db.Comercios.IgnoreQueryFilters().AnyAsync(c => c.Ruc == ruc));
        Assert.Equal(0, await db.Suscripciones.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync());
    }

    [DockerAvailableFact]
    public async Task Alta_ConMetodoPagoEnMinusculas_GuardaElValorCanonico()
    {
        var ruc = NuevoRuc();
        var response = await Client.PostAsJsonAsync("/api/admin/comercios", new
        {
            ruc,
            razonSocial = "Minúsculas SA",
            planId = 1,
            licencia = new { metodoPago = "transferencia" }
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await using var db = CreateDbContext();
        var comercio = await db.Comercios.IgnoreQueryFilters().SingleAsync(c => c.Ruc == ruc);
        var pago = await db.PagosComercio.IgnoreQueryFilters().SingleAsync(p => p.ComercioId == comercio.Id);
        Assert.Equal("Transferencia", pago.MetodoPago);
    }

    [DockerAvailableFact]
    public async Task Alta_ConMetodoPagoVacio_DevuelveMetodoPagoRequeridoYNoPersisteNada()
    {
        var ruc = NuevoRuc();
        var response = await Client.PostAsJsonAsync("/api/admin/comercios", new
        {
            ruc,
            razonSocial = "Vacío SA",
            planId = 1,
            licencia = new { metodoPago = "" }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("METODO_PAGO_REQUERIDO", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        Assert.False(await db.Comercios.IgnoreQueryFilters().AnyAsync(c => c.Ruc == ruc));
    }

    [DockerAvailableFact]
    public async Task Convertir_ConMetodoPagoInvalido_Devuelve400YElTrialSigueIntacto()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Trial", planId: 1, montoCuota: 0m);

        var response = await Client.PostAsJsonAsync($"/api/admin/trials/{suscripcion.Id}/convertir",
            new { planId = 2, licencia = new { metodoPago = "Bitcoin" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("METODO_PAGO_INVALIDO", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        var despues = await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.Id == suscripcion.Id);
        Assert.Equal("Trial", despues.Estado);
        Assert.Equal(1, despues.PlanId);
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
    }

    [DockerAvailableFact]
    public async Task Convertir_ConMetodoPagoEnMinusculas_GuardaElValorCanonico()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Trial", planId: 1, montoCuota: 0m);

        var response = await Client.PostAsJsonAsync($"/api/admin/trials/{suscripcion.Id}/convertir",
            new { planId = 2, licencia = new { metodoPago = "transferencia" } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var db = CreateDbContext();
        var licencia = await db.PagosComercio.IgnoreQueryFilters()
            .SingleAsync(p => p.ComercioId == comercio.Id && p.Tipo == TiposPago.Licencia);
        Assert.Equal("Transferencia", licencia.MetodoPago);
    }

    [DockerAvailableFact]
    public async Task Convertir_ConMetodoPagoVacio_DevuelveMetodoPagoRequerido()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Trial", planId: 1, montoCuota: 0m);

        var response = await Client.PostAsJsonAsync($"/api/admin/trials/{suscripcion.Id}/convertir",
            new { planId = 2, licencia = new { metodoPago = "  " } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("METODO_PAGO_REQUERIDO", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        Assert.Equal("Trial", (await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.Id == suscripcion.Id)).Estado);
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
    }

    [DockerAvailableFact]
    public async Task RegistrarPago_ConMetodoPagoInvalido_Devuelve400SinPagoNiCambios()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Activa");

        var response = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/pagos",
            new { montoPagado = 50m, metodoPago = "Bitcoin", referencia = (string?)null, registradoPor = 999 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("METODO_PAGO_INVALIDO", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
        var despues = await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.Id == suscripcion.Id);
        Assert.Equal(suscripcion.FechaProximoCorte, despues.FechaProximoCorte);
        Assert.Equal(suscripcion.Estado, despues.Estado);
    }

    [DockerAvailableFact]
    public async Task RegistrarPago_ConMetodoPagoEnMinusculas_GuardaElValorCanonico()
    {
        var (comercio, _) = await CrearComercioConSuscripcionAsync("Activa");

        var response = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/pagos",
            new { montoPagado = 50m, metodoPago = "transferencia", referencia = (string?)null, registradoPor = 999 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var db = CreateDbContext();
        var pago = await db.PagosComercio.IgnoreQueryFilters().SingleAsync(p => p.ComercioId == comercio.Id);
        Assert.Equal("Transferencia", pago.MetodoPago);
    }

    [DockerAvailableFact]
    public async Task RegistrarPago_ConMetodoPagoVacio_DevuelveMetodoPagoRequerido()
    {
        var (comercio, _) = await CrearComercioConSuscripcionAsync("Activa");

        var response = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/pagos",
            new { montoPagado = 50m, metodoPago = "", referencia = (string?)null, registradoPor = 999 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("METODO_PAGO_REQUERIDO", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
    }

    [DockerAvailableFact]
    public async Task Licencia_ConMetodoPagoInvalido_Devuelve400SinPago()
    {
        var (comercio, _) = await CrearComercioConSuscripcionAsync("Activa");

        var response = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/licencia",
            new { metodoPago = "Bitcoin" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("METODO_PAGO_INVALIDO", body.GetProperty("code").GetString());

        await using var db = CreateDbContext();
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
    }

    [DockerAvailableFact]
    public async Task Licencia_ConMetodoPagoEnMinusculas_GuardaElValorCanonico()
    {
        var (comercio, _) = await CrearComercioConSuscripcionAsync("Activa");

        var response = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/licencia",
            new { metodoPago = "transferencia" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Transferencia", body.GetProperty("metodoPago").GetString());

        await using var db = CreateDbContext();
        var pago = await db.PagosComercio.IgnoreQueryFilters().SingleAsync(p => p.ComercioId == comercio.Id);
        Assert.Equal("Transferencia", pago.MetodoPago);
    }

    [DockerAvailableFact]
    public async Task Licencia_ConMetodoPagoVacio_DevuelveMetodoPagoRequerido()
    {
        var (comercio, _) = await CrearComercioConSuscripcionAsync("Activa");

        var response = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/licencia",
            new { metodoPago = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("METODO_PAGO_REQUERIDO", body.GetProperty("code").GetString());
    }

    // ───────────────────────── Resumen de cobro ─────────────────────────

    [DockerAvailableFact]
    public async Task Cobro_LicenciaPendienteYLuegoPagada_ReflejaElEstado()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Activa", planId: 2, montoCuota: 200m);

        // Licencia pendiente: monto pendiente = Precio del plan vigente, sin bloqueo del comercio
        var pendiente = await Client.GetAsync($"/api/admin/comercios/{comercio.Id}/cobro");
        Assert.Equal(HttpStatusCode.OK, pendiente.StatusCode);
        var r1 = await pendiente.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, r1.GetProperty("planId").GetInt32());
        Assert.Equal("Intermedio", r1.GetProperty("planNombre").GetString());
        Assert.Equal(750m, r1.GetProperty("licenciaPrecio").GetDecimal());
        Assert.Equal(200m, r1.GetProperty("cuotaMensual").GetDecimal());
        Assert.False(r1.GetProperty("licenciaPagada").GetBoolean());
        Assert.Equal(750m, r1.GetProperty("licenciaMonto").GetDecimal());
        // La API omite las propiedades nulas (WhenWritingNull): ausente o null equivale a "sin valor"
        Assert.True(!r1.TryGetProperty("licenciaFechaPago", out var fechaPendiente)
            || fechaPendiente.ValueKind == JsonValueKind.Null);
        Assert.True(!r1.TryGetProperty("motivoSuspension", out var motivo)
            || motivo.ValueKind == JsonValueKind.Null);
        Assert.Equal("Activo", r1.GetProperty("comercioEstado").GetString());
        Assert.Equal("Activa", r1.GetProperty("cuotaEstado").GetString());
        Assert.Equal(200m, r1.GetProperty("cuotaMonto").GetDecimal());

        // Tras pagar la licencia consta como pagada, con su monto y fecha
        var pago = await Client.PostAsJsonAsync($"/api/admin/comercios/{comercio.Id}/licencia",
            new { metodoPago = "Transferencia" });
        Assert.Equal(HttpStatusCode.OK, pago.StatusCode);

        var pagada = await Client.GetAsync($"/api/admin/comercios/{comercio.Id}/cobro");
        var r2 = await pagada.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(r2.GetProperty("licenciaPagada").GetBoolean());
        Assert.Equal(750m, r2.GetProperty("licenciaMonto").GetDecimal());
        Assert.NotEqual(JsonValueKind.Null, r2.GetProperty("licenciaFechaPago").ValueKind);
        Assert.Equal(suscripcion.FechaProximoCorte.ToString("yyyy-MM-dd"),
            r2.GetProperty("proximoCorte").GetString());
    }

    [DockerAvailableFact]
    public async Task Cobro_ComercioInexistente_Devuelve404()
    {
        var response = await Client.GetAsync("/api/admin/comercios/987654/cobro");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("COMERCIO_NOT_FOUND", body.GetProperty("code").GetString());
    }

    // ───────────────────────── Cambio de plan sincronizado ─────────────────────────

    [DockerAvailableFact]
    public async Task CambiarPlan_SobreTrial_SincronizaComercioYSuscripcionSinPagos()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Trial", planId: 1, montoCuota: 0m);

        var response = await Client.PatchAsJsonAsync($"/api/admin/comercios/{comercio.Id}/plan", new { planId = 3 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var db = CreateDbContext();
        var comercioDespues = await db.Comercios.IgnoreQueryFilters().SingleAsync(c => c.Id == comercio.Id);
        var suscripcionDespues = await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.Id == suscripcion.Id);
        Assert.Equal(3, comercioDespues.PlanId);
        Assert.Equal(3, suscripcionDespues.PlanId);
        // Sigue siendo trial, con la cuota del ciclo vigente intacta
        Assert.Equal("Trial", suscripcionDespues.Estado);
        Assert.Equal(0m, suscripcionDespues.MontoCuota);
        Assert.Equal(suscripcion.FechaProximoCorte, suscripcionDespues.FechaProximoCorte);
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
    }

    [DockerAvailableFact]
    public async Task Update_CambiandoPlan_SincronizaSuscripcionActivaSinTocarLaCuotaVigente()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Activa", planId: 1, montoCuota: 50m);

        var response = await Client.PutAsJsonAsync($"/api/admin/comercios/{comercio.Id}",
            new { razonSocial = "Renombrado SA", planId = 2, usaFacturacionSRI = false });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var db = CreateDbContext();
        var comercioDespues = await db.Comercios.IgnoreQueryFilters().SingleAsync(c => c.Id == comercio.Id);
        var suscripcionDespues = await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.Id == suscripcion.Id);
        Assert.Equal("Renombrado SA", comercioDespues.RazonSocial);
        Assert.Equal(2, comercioDespues.PlanId);
        Assert.Equal(2, suscripcionDespues.PlanId);
        // La mensualidad del plan nuevo entra en el siguiente pago, no en el ciclo vigente
        Assert.Equal(50m, suscripcionDespues.MontoCuota);
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
    }

    [DockerAvailableFact]
    public async Task CambiarPlan_AlMismoPlan_NoModificaNada()
    {
        var (comercio, suscripcion) = await CrearComercioConSuscripcionAsync("Activa", planId: 2, montoCuota: 200m);

        var response = await Client.PatchAsJsonAsync($"/api/admin/comercios/{comercio.Id}/plan", new { planId = 2 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var db = CreateDbContext();
        Assert.Equal(2, (await db.Comercios.IgnoreQueryFilters().SingleAsync(c => c.Id == comercio.Id)).PlanId);
        var despues = await db.Suscripciones.IgnoreQueryFilters().SingleAsync(s => s.Id == suscripcion.Id);
        Assert.Equal(2, despues.PlanId);
        Assert.Equal(200m, despues.MontoCuota);
        Assert.Equal(0, await db.PagosComercio.IgnoreQueryFilters().CountAsync(p => p.ComercioId == comercio.Id));
    }
}
