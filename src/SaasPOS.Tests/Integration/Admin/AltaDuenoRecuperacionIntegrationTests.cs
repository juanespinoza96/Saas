using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Domain.Entities;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Admin;

/// <summary>
/// Temporal inicial del Dueño, recuperación y regresión del POS con PostgreSQL real
/// (spec alta-dueno-desde-superadmin, tarea 5.3).
/// Valida los requisitos 2.7-2.14, 5.3-5.6, 7.4, 8.4, 8.5 y 8.7.
/// Cada prueba usa su propia fábrica de la API, por lo que el rate limiter de recuperación
/// (3/hora por IP) y el de login (3 por IP+correo) arrancan en cero y no se acumulan entre pruebas.
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Admin")]
public class AltaDuenoRecuperacionIntegrationTests : AltaDuenoIntegrationTestBase
{
    private const string ClaveDefinitiva = "Nueva123@abc";

    public AltaDuenoRecuperacionIntegrationTests(PostgresFixture fixture) : base(fixture) { }

    // ---------- Apoyos ----------

    /// <summary>Datos del alta devueltos por el endpoint, más el comercio sembrado.</summary>
    private sealed record DuenoCreado(
        int ComercioId, int UsuarioId, string Email, int SolicitudId, string TempPassword);

    /// <summary>Siembra un comercio y crea su Dueño con el endpoint real del alta (como SuperAdmin).</summary>
    private async Task<DuenoCreado> CrearDuenoPorAltaAsync(
        PlanPrueba plan = PlanPrueba.Basico, bool conSucursal = false)
    {
        var c = await SembrarComercioAsync(plan, conSucursal: conSucursal);
        var email = NuevoEmailDueno();

        var r = await Client.PostAsJsonAsync(
            $"/api/admin/comercios/{c.ComercioId}/dueno", new { nombre = "Dueño Alta", email });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);

        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        return new DuenoCreado(
            c.ComercioId,
            json.GetProperty("usuario").GetProperty("id").GetInt32(),
            email,
            json.GetProperty("solicitudId").GetInt32(),
            json.GetProperty("tempPassword").GetString()!);
    }

    /// <summary>Simula el vencimiento de las solicitudes Aprobadas del usuario ajustando sus fechas en la BD.</summary>
    private async Task VencerTemporalesAsync(int usuarioId)
    {
        await using var db = CreateDbContext();
        var aprobadas = await db.SolicitudesRecuperacion.IgnoreQueryFilters()
            .Where(s => s.UsuarioId == usuarioId && s.Estado == "Aprobada").ToListAsync();
        foreach (var s in aprobadas)
        {
            s.FechaSolicitud = DateTime.UtcNow.AddHours(-25);
            s.FechaResolucion = DateTime.UtcNow.AddHours(-25);
            s.FechaExpiracion = DateTime.UtcNow.AddHours(-1);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Cliente anónimo sobre la misma fábrica, para login y solicitud de recuperación.</summary>
    private HttpClient ClienteAnonimo() => Factory.CreateClient();

    private static async Task<(HttpStatusCode Status, string? Token)> LoginAsync(
        HttpClient cliente, string email, string password)
    {
        var r = await cliente.PostAsJsonAsync("/api/tenants/auth/login", new { email, password });
        if (r.StatusCode != HttpStatusCode.OK) return (r.StatusCode, null);
        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        return (r.StatusCode, json.GetProperty("token").GetString());
    }

    private static bool TieneMustChangePassword(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token)
            .Claims.Any(c => c.Type == "must_change_password" && c.Value == "true");

    private static async Task<string?> CodigoAsync(HttpResponseMessage r)
    {
        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("code").GetString();
    }

    // ---------- Reconsulta de la temporal inicial por el SuperAdmin ----------

    [DockerAvailableFact]
    public async Task Pending_ListaLaSolicitudInicialAprobadaConTemporalVigente()
    {
        var d = await CrearDuenoPorAltaAsync();

        var r = await Client.GetAsync("/api/admin/password-recovery/pending");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var lista = await r.Content.ReadFromJsonAsync<JsonElement>();
        var item = lista.EnumerateArray().Single(x => x.GetProperty("requestId").GetInt32() == d.SolicitudId);
        Assert.Equal("Aprobada", item.GetProperty("estado").GetString());
        Assert.Equal(d.UsuarioId, item.GetProperty("usuarioId").GetInt32());
        Assert.Equal("Dueño", item.GetProperty("rol").GetString());
        Assert.Equal(d.ComercioId, item.GetProperty("comercioId").GetInt32());
        Assert.True(item.GetProperty("tienePasswordTemporalVigente").GetBoolean());
        Assert.True(item.GetProperty("minutosRestantes").GetInt32() > 0);
    }

    [DockerAvailableFact]
    public async Task TempPassword_ReconsultaMientrasVigente_Y410CuandoVencio()
    {
        var d = await CrearDuenoPorAltaAsync();
        var url = $"/api/admin/password-recovery/{d.SolicitudId}/temp-password";

        // Reconsulta repetida mientras está vigente: devuelve siempre la misma temporal del alta.
        for (var i = 0; i < 2; i++)
        {
            var vigente = await Client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, vigente.StatusCode);
            var json = await vigente.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(d.TempPassword, json.GetProperty("tempPassword").GetString());
        }

        await VencerTemporalesAsync(d.UsuarioId);

        var vencida = await Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Gone, vencida.StatusCode);
        Assert.DoesNotContain(d.TempPassword, await vencida.Content.ReadAsStringAsync());
    }

    // ---------- Login con la temporal inicial ----------

    [DockerAvailableFact]
    public async Task Login_ConTemporalVigente_ConcedeAccesoConMustChangePassword()
    {
        var d = await CrearDuenoPorAltaAsync();

        var (status, token) = await LoginAsync(ClienteAnonimo(), d.Email, d.TempPassword);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(string.IsNullOrEmpty(token));
        Assert.True(TieneMustChangePassword(token!), "El token debe llevar must_change_password=true.");
    }

    [DockerAvailableFact]
    public async Task Login_ConTemporalVencida_Devuelve401()
    {
        var d = await CrearDuenoPorAltaAsync();
        await VencerTemporalesAsync(d.UsuarioId);

        var (status, token) = await LoginAsync(ClienteAnonimo(), d.Email, d.TempPassword);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Null(token);
    }

    [DockerAvailableFact]
    public async Task CambioDeContrasena_BorraElCifradoYDesactivaDebeCambiarPassword()
    {
        var d = await CrearDuenoPorAltaAsync();
        var anonimo = ClienteAnonimo();
        var (status, token) = await LoginAsync(anonimo, d.Email, d.TempPassword);
        Assert.Equal(HttpStatusCode.OK, status);

        var autenticado = Factory.CreateClient();
        autenticado.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var cambio = await autenticado.PostAsJsonAsync(
            "/api/tenants/auth/change-password", new { newPassword = ClaveDefinitiva });

        Assert.Equal(HttpStatusCode.OK, cambio.StatusCode);
        await using var db = CreateDbContext();
        var usuario = await db.Usuarios.IgnoreQueryFilters().SingleAsync(u => u.Id == d.UsuarioId);
        Assert.False(usuario.DebeCambiarPassword);
        var solicitud = await db.SolicitudesRecuperacion.IgnoreQueryFilters().SingleAsync(s => s.Id == d.SolicitudId);
        Assert.Null(solicitud.PasswordTemporalCifrada);

        // La contraseña definitiva ya sirve para entrar y el token deja de exigir el cambio.
        var (statusNueva, tokenNuevo) = await LoginAsync(ClienteAnonimo(), d.Email, ClaveDefinitiva);
        Assert.Equal(HttpStatusCode.OK, statusNueva);
        Assert.False(TieneMustChangePassword(tokenNuevo!));
    }

    [DockerAvailableFact]
    public async Task Dueno_PuedeCrearSolicitudPendienteTrasElAlta()
    {
        var d = await CrearDuenoPorAltaAsync();

        var r = await ClienteAnonimo().PostAsJsonAsync(
            "/api/tenants/auth/password-recovery/request", new { email = d.Email });

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        await using var db = CreateDbContext();
        var solicitudes = await db.SolicitudesRecuperacion.IgnoreQueryFilters()
            .Where(s => s.UsuarioId == d.UsuarioId).ToListAsync();
        Assert.Equal(2, solicitudes.Count);
        Assert.Single(solicitudes, s => s.Estado == "Pendiente");
        // La solicitud inicial Aprobada no se toca.
        var inicial = Assert.Single(solicitudes, s => s.Id == d.SolicitudId);
        Assert.Equal("Aprobada", inicial.Estado);
    }

    // ---------- Escenario completo ----------

    [DockerAvailableFact]
    public async Task EscenarioCompleto_AltaVencimientoSolicitudAprobacionYLoginConNuevaTemporal()
    {
        // 1. Alta del Dueño por el SuperAdmin.
        var d = await CrearDuenoPorAltaAsync();

        // 2. La temporal inicial vence sin haberse usado: el login con ella es rechazado.
        await VencerTemporalesAsync(d.UsuarioId);
        var anonimo = ClienteAnonimo();
        var (statusVencida, _) = await LoginAsync(anonimo, d.Email, d.TempPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, statusVencida);

        // 3. El Dueño solicita la recuperación de su contraseña.
        var solicitud = await anonimo.PostAsJsonAsync(
            "/api/tenants/auth/password-recovery/request", new { email = d.Email });
        Assert.Equal(HttpStatusCode.OK, solicitud.StatusCode);

        var pendiente = await Client.GetAsync("/api/admin/password-recovery/pending");
        var lista = await pendiente.Content.ReadFromJsonAsync<JsonElement>();
        var item = lista.EnumerateArray().Single(x =>
            x.GetProperty("usuarioId").GetInt32() == d.UsuarioId && x.GetProperty("estado").GetString() == "Pendiente");
        var idPendiente = item.GetProperty("requestId").GetInt32();

        // 4. El SuperAdmin aprueba y obtiene la nueva temporal.
        var aprobacion = await Client.PostAsJsonAsync($"/api/admin/password-recovery/approve/{idPendiente}", new { });
        Assert.Equal(HttpStatusCode.OK, aprobacion.StatusCode);
        var nueva = (await aprobacion.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tempPassword").GetString()!;
        Assert.NotEqual(d.TempPassword, nueva);

        // 5. El Dueño entra con la nueva temporal aunque la solicitud inicial siga vencida y Aprobada.
        var (statusNueva, token) = await LoginAsync(ClienteAnonimo(), d.Email, nueva);
        Assert.Equal(HttpStatusCode.OK, statusNueva);
        Assert.True(TieneMustChangePassword(token!));
    }

    // ---------- Regresión del POS con el Dueño creado por el alta ----------

    [DockerAvailableFact]
    public async Task Pos_DuenoDelAlta_CreaCajeroRespetandoRolesYLimiteDelPlanBasico()
    {
        var d = await CrearDuenoPorAltaAsync(PlanPrueba.Basico, conSucursal: true);
        int sucursalId;
        await using (var db = CreateDbContext())
            sucursalId = await db.Sucursales.IgnoreQueryFilters()
                .Where(s => s.ComercioId == d.ComercioId).Select(s => s.Id).SingleAsync();
        AuthenticateAs(d.UsuarioId, d.ComercioId, "Dueño");

        object NuevoUsuario(string rol) => new
        {
            nombre = "Usuario POS",
            email = $"pos-{Guid.NewGuid():N}@test.com",
            password = "Test123!abc",
            rol,
            sucursalId
        };

        // Rol fuera del plan Básico: denegado.
        var gerente = await Client.PostAsJsonAsync("/api/tenants/usuarios", NuevoUsuario("Gerente"));
        Assert.Equal(HttpStatusCode.Forbidden, gerente.StatusCode);
        Assert.Equal("ROLE_NOT_ALLOWED", await CodigoAsync(gerente));

        // Dueño (1) + primer Cajero (2) = límite de 2 usuarios del plan Básico.
        var primero = await Client.PostAsJsonAsync("/api/tenants/usuarios", NuevoUsuario("Cajero"));
        Assert.Equal(HttpStatusCode.Created, primero.StatusCode);

        // El Dueño cuenta en el límite: un segundo Cajero supera el tope.
        var segundo = await Client.PostAsJsonAsync("/api/tenants/usuarios", NuevoUsuario("Cajero"));
        Assert.Equal(HttpStatusCode.Forbidden, segundo.StatusCode);
        Assert.Equal("USER_LIMIT_EXCEEDED", await CodigoAsync(segundo));

        await using var verif = CreateDbContext();
        Assert.Equal(2, await verif.Usuarios.IgnoreQueryFilters().CountAsync(u => u.ComercioId == d.ComercioId && u.Activo));
    }

    [DockerAvailableFact]
    public async Task Pos_DuenoDelAlta_NoPuedeAsignarRolDueno_Ni_RolesDisponiblesLoOfrece()
    {
        var d = await CrearDuenoPorAltaAsync(PlanPrueba.Empresarial, conSucursal: true);
        AuthenticateAs(d.UsuarioId, d.ComercioId, "Dueño");
        var email = $"otro-dueno-{Guid.NewGuid():N}@test.com";

        var r = await Client.PostAsJsonAsync("/api/tenants/usuarios",
            new { nombre = "Otro", email, password = "Test123!abc", rol = "Dueño", sucursalId = (int?)null });

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("ASIGNAR_DUENO_NO_PERMITIDO", await CodigoAsync(r));
        await using (var db = CreateDbContext())
            Assert.False(await db.Usuarios.IgnoreQueryFilters().AnyAsync(u => u.Email == email));

        var roles = await Client.GetAsync("/api/tenants/roles-disponibles");
        Assert.Equal(HttpStatusCode.OK, roles.StatusCode);
        var lista = (await roles.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Select(x => x.GetProperty("id").GetString()).ToList();
        Assert.DoesNotContain("Dueño", lista);
        Assert.Contains("Cajero", lista);
    }
}
