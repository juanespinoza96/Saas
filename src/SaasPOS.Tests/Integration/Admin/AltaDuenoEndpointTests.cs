using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaasPOS.Application.Interfaces;
using SaasPOS.Infrastructure.Services;
using SaasPOS.Tests.Integration.Fixtures;

namespace SaasPOS.Tests.Integration.Admin;

/// <summary>
/// POST /api/admin/comercios/{id}/dueno con PostgreSQL real (spec alta-dueno-desde-superadmin, tarea 5.2).
/// Cubre casos HTTP, seguridad, reglas de plan/estado, auditoría, atomicidad y carreras.
/// </summary>
[Collection("Postgres")]
[Trait("Category", "Integration")]
[Trait("Section", "Admin")]
public class AltaDuenoEndpointTests : AltaDuenoIntegrationTestBase
{
    public AltaDuenoEndpointTests(PostgresFixture fixture) : base(fixture) { }

    private static string Url(int comercioId) => $"/api/admin/comercios/{comercioId}/dueno";

    private static object Cuerpo(string email, string nombre = "Dueño de Prueba") => new { nombre, email };

    private static async Task<string?> CodigoAsync(HttpResponseMessage r)
    {
        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("code").GetString();
    }

    // ---------- Casos HTTP ----------

    [DockerAvailableFact]
    public async Task Alta_Valida_Devuelve201ConCuerpoEsperadoYPersisteDatos()
    {
        var c = await SembrarComercioAsync();
        var email = NuevoEmailDueno();

        var r = await Client.PostAsJsonAsync(Url(c.ComercioId), new { nombre = "  Ana Dueña  ", email = $"  {email}  " });

        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.Contains("no-store", r.Headers.CacheControl?.ToString() ?? "");
        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        var usuario = json.GetProperty("usuario");
        Assert.Equal("Ana Dueña", usuario.GetProperty("nombre").GetString());
        Assert.Equal(email, usuario.GetProperty("email").GetString());
        Assert.Equal("Dueño", usuario.GetProperty("rol").GetString());
        Assert.True(usuario.GetProperty("activo").GetBoolean());
        Assert.Equal(12, json.GetProperty("tempPassword").GetString()!.Length);
        Assert.True(json.GetProperty("fechaExpiracion").GetDateTime() > DateTime.UtcNow.AddHours(23));

        await using var db = CreateDbContext();
        var u = await db.Usuarios.IgnoreQueryFilters().SingleAsync(x => x.Email == email);
        Assert.Equal(c.ComercioId, u.ComercioId);
        Assert.Null(u.SucursalId);
        Assert.True(u.DebeCambiarPassword);
        var sol = await db.SolicitudesRecuperacion.IgnoreQueryFilters().SingleAsync(s => s.UsuarioId == u.Id);
        Assert.Equal("Aprobada", sol.Estado);
        Assert.Equal(SuperAdminId, sol.AprobadoPor);
        Assert.Equal(json.GetProperty("solicitudId").GetInt32(), sol.Id);
    }

    [DockerAvailableFact]
    public async Task ComercioInexistente_Devuelve404()
    {
        var r = await Client.PostAsJsonAsync(Url(987654), Cuerpo(NuevoEmailDueno()));

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("COMERCIO_NOT_FOUND", await CodigoAsync(r));
    }

    [DockerAvailableFact]
    public async Task ComercioConDuenoActivo_Devuelve409OwnerAlreadyExists_SinCrearDatos()
    {
        var c = await SembrarComercioAsync();
        await SembrarUsuarioAsync(c.ComercioId, "Dueño");
        var email = NuevoEmailDueno();

        var r = await Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(email));

        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("OWNER_ALREADY_EXISTS", await CodigoAsync(r));
        await using var db = CreateDbContext();
        Assert.False(await db.Usuarios.IgnoreQueryFilters().AnyAsync(x => x.Email == email));
        Assert.Equal(0, await db.SolicitudesRecuperacion.IgnoreQueryFilters().CountAsync());
    }

    [DockerAvailableFact]
    public async Task CorreoDuplicadoEnOtroComercio_Devuelve409EmailAlreadyExists()
    {
        var a = await SembrarComercioAsync();
        var b = await SembrarComercioAsync();
        var existente = await SembrarUsuarioAsync(a.ComercioId, "Cajero");

        var r = await Client.PostAsJsonAsync(Url(b.ComercioId), Cuerpo(existente.Email));

        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("EMAIL_ALREADY_EXISTS", await CodigoAsync(r));
        await using var db = CreateDbContext();
        Assert.False(await db.Usuarios.IgnoreQueryFilters().AnyAsync(x => x.ComercioId == b.ComercioId));
    }

    [DockerAvailableFact]
    public async Task DatosInvalidos_Devuelve400_SinCrearDatos()
    {
        var c = await SembrarComercioAsync();

        var casos = new object[]
        {
            new { nombre = "", email = NuevoEmailDueno() },
            new { nombre = "Ana", email = "" },
            new { nombre = "Ana", email = "no-es-correo" },
            new { nombre = new string('a', 201), email = NuevoEmailDueno() },
            new { nombre = "Ana", email = new string('a', 250) + "@test.com" },
        };

        foreach (var cuerpo in casos)
        {
            var r = await Client.PostAsJsonAsync(Url(c.ComercioId), cuerpo);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Equal("DATOS_INVALIDOS", await CodigoAsync(r));
        }

        await using var db = CreateDbContext();
        Assert.False(await db.Usuarios.IgnoreQueryFilters().AnyAsync(x => x.ComercioId == c.ComercioId));
    }

    [DockerAvailableFact]
    public async Task SinToken_Devuelve401()
    {
        var c = await SembrarComercioAsync();
        Client.DefaultRequestHeaders.Authorization = null;

        var r = await Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(NuevoEmailDueno()));

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [DockerAvailableFact]
    public async Task RolesDelPos_Reciben403_SinCrearDatos()
    {
        var c = await SembrarComercioAsync(PlanPrueba.Empresarial, conSucursal: true);

        foreach (var rol in new[] { "Dueño", "Gerente", "Supervisor", "Cajero", "Bodeguero" })
        {
            var usuario = await SembrarUsuarioAsync(c.ComercioId, rol, sucursalId: c.SucursalId);
            AuthenticateAs(usuario.Id, c.ComercioId, rol, c.SucursalId);
            var email = NuevoEmailDueno();

            var r = await Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(email));

            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            await using var db = CreateDbContext();
            Assert.False(await db.Usuarios.IgnoreQueryFilters().AnyAsync(x => x.Email == email));
        }

        await using var db2 = CreateDbContext();
        Assert.Equal(0, await db2.SolicitudesRecuperacion.IgnoreQueryFilters().CountAsync());
    }

    // ---------- Estados y planes ----------

    [DockerAvailableFact]
    public async Task Alta_PermitidaEnComercioSuspendido()
    {
        var c = await SembrarComercioAsync(estadoComercio: "Suspendido", estadoSuscripcion: "Suspendida", motivoSuspension: "Administrativa");

        var r = await Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(NuevoEmailDueno()));

        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
    }

    [DockerAvailableFact]
    public async Task Alta_PermitidaEnSuscripcionTrialYTrialExpirado()
    {
        var trial = await SembrarComercioAsync(estadoSuscripcion: "Trial");
        var expirado = await SembrarComercioAsync(estadoComercio: "Suspendido", estadoSuscripcion: "Trial_Expirado", motivoSuspension: "TrialExpirado");

        var r1 = await Client.PostAsJsonAsync(Url(trial.ComercioId), Cuerpo(NuevoEmailDueno()));
        var r2 = await Client.PostAsJsonAsync(Url(expirado.ComercioId), Cuerpo(NuevoEmailDueno()));

        Assert.Equal(HttpStatusCode.Created, r1.StatusCode);
        Assert.Equal(HttpStatusCode.Created, r2.StatusCode);
    }

    [DockerAvailableFact]
    public async Task Alta_EnLosTresPlanes_ConComercioLleno_IgnoraLimiteYNoAsignaSucursal()
    {
        // Usuarios sembrados por plan para llenar (o superar) el límite de usuarios.
        var llenado = new Dictionary<PlanPrueba, int>
        {
            [PlanPrueba.Basico] = 2,
            [PlanPrueba.Intermedio] = 3,
            [PlanPrueba.Empresarial] = 5
        };

        foreach (var (plan, cantidad) in llenado)
        {
            var c = await SembrarComercioAsync(plan);
            for (var i = 0; i < cantidad; i++)
                await SembrarUsuarioAsync(c.ComercioId, "Cajero");
            var email = NuevoEmailDueno();

            var r = await Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(email));

            Assert.Equal(HttpStatusCode.Created, r.StatusCode);
            await using var db = CreateDbContext();
            var dueno = await db.Usuarios.IgnoreQueryFilters().SingleAsync(x => x.Email == email);
            Assert.Null(dueno.SucursalId);
        }
    }

    [DockerAvailableFact]
    public async Task TemporalNoAparece_EnListadoDeUsuariosDelComercio()
    {
        var c = await SembrarComercioAsync();
        var r = await Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(NuevoEmailDueno()));
        var temporal = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tempPassword").GetString()!;

        var lista = await Client.GetAsync($"/api/admin/comercios/{c.ComercioId}/usuarios");

        Assert.Equal(HttpStatusCode.OK, lista.StatusCode);
        var raw = await lista.Content.ReadAsStringAsync();
        Assert.DoesNotContain(temporal, raw);
        Assert.Contains("Dueño", raw);
    }

    // ---------- Auditoría y atomicidad ----------

    [DockerAvailableFact]
    public async Task Auditoria_RegistraCrearSobreUsuarios_SinSecretos()
    {
        var c = await SembrarComercioAsync();
        var email = NuevoEmailDueno();
        var r = await Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(email, "Auditado"));
        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        var temporal = json.GetProperty("tempPassword").GetString()!;

        await using var db = CreateDbContext();
        var dueno = await db.Usuarios.IgnoreQueryFilters().SingleAsync(x => x.Email == email);
        var sol = await db.SolicitudesRecuperacion.IgnoreQueryFilters().SingleAsync(s => s.UsuarioId == dueno.Id);
        var log = await db.LogsAuditoria.SingleAsync(l => l.TablaAfectada == "Usuarios" && l.RegistroId == dueno.Id.ToString());

        Assert.Equal("Crear", log.Accion);
        Assert.Equal(c.ComercioId, log.ComercioId);
        Assert.Equal(SuperAdminId, log.UsuarioId);
        Assert.Null(log.ValoresAnteriores);

        var nuevos = JsonDocument.Parse(log.ValoresNuevos!).RootElement;
        Assert.Equal(dueno.Id, nuevos.GetProperty("Id").GetInt32());
        Assert.Equal("Auditado", nuevos.GetProperty("Nombre").GetString());
        Assert.Equal(email, nuevos.GetProperty("Email").GetString());
        Assert.Equal("Dueño", nuevos.GetProperty("Rol").GetString());
        Assert.Equal(JsonValueKind.Null, nuevos.GetProperty("SucursalId").ValueKind);
        Assert.True(nuevos.GetProperty("Activo").GetBoolean());

        Assert.DoesNotContain(temporal, log.ValoresNuevos);
        Assert.DoesNotContain(dueno.PasswordHash, log.ValoresNuevos);
        Assert.DoesNotContain(sol.PasswordTemporalCifrada!, log.ValoresNuevos);
    }

    [DockerAvailableFact]
    public async Task FallaEnAuditoria_RevierteUsuarioSolicitudYLog()
    {
        var c = await SembrarComercioAsync();
        var email = NuevoEmailDueno();

        // Cliente con una auditoría que persiste el log y luego falla, tras crear usuario y solicitud.
        using var fabrica = Factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
        {
            services.AddScoped<IAuditService>(sp =>
                new AuditoriaQueFalla(ActivatorUtilities.CreateInstance<AuditService>(sp)));
        }));
        var cliente = fabrica.CreateClient();
        cliente.DefaultRequestHeaders.Authorization = Client.DefaultRequestHeaders.Authorization;

        var r = await cliente.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(email));

        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        await using var db = CreateDbContext();
        Assert.False(await db.Usuarios.IgnoreQueryFilters().AnyAsync(x => x.Email == email));
        Assert.Equal(0, await db.SolicitudesRecuperacion.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await db.LogsAuditoria.CountAsync(l => l.TablaAfectada == "Usuarios" && l.Accion == "Crear"));
    }

    // ---------- Carreras ----------

    [DockerAvailableFact]
    public async Task CarreraMismoComercio_UnaAltaGanaYLaOtraRecibe409OwnerAlreadyExists()
    {
        var c = await SembrarComercioAsync();
        var email1 = NuevoEmailDueno();
        var email2 = NuevoEmailDueno();

        var respuestas = await Task.WhenAll(
            Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(email1)),
            Client.PostAsJsonAsync(Url(c.ComercioId), Cuerpo(email2)));

        Assert.Single(respuestas, x => x.StatusCode == HttpStatusCode.Created);
        var perdedora = Assert.Single(respuestas, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("OWNER_ALREADY_EXISTS", await CodigoAsync(perdedora));

        await using var db = CreateDbContext();
        Assert.Equal(1, await db.Usuarios.IgnoreQueryFilters().CountAsync(u => u.ComercioId == c.ComercioId && u.Rol == "Dueño" && u.Activo));
    }

    [DockerAvailableFact]
    public async Task CarreraMismoCorreo_UnaAltaGanaYLaOtraRecibe409EmailAlreadyExists()
    {
        var a = await SembrarComercioAsync();
        var b = await SembrarComercioAsync();
        var email = NuevoEmailDueno();

        var respuestas = await Task.WhenAll(
            Client.PostAsJsonAsync(Url(a.ComercioId), Cuerpo(email)),
            Client.PostAsJsonAsync(Url(b.ComercioId), Cuerpo(email)));

        Assert.Single(respuestas, x => x.StatusCode == HttpStatusCode.Created);
        var perdedora = Assert.Single(respuestas, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("EMAIL_ALREADY_EXISTS", await CodigoAsync(perdedora));

        await using var db = CreateDbContext();
        Assert.Equal(1, await db.Usuarios.IgnoreQueryFilters().CountAsync(u => u.Email == email));
    }

    /// <summary>Decorador de auditoría: registra el log y después lanza, para forzar la reversión.</summary>
    private sealed class AuditoriaQueFalla : IAuditService
    {
        private readonly IAuditService _real;
        public AuditoriaQueFalla(IAuditService real) => _real = real;

        public async Task RegistrarAsync(int comercioId, int? usuarioId, string accion, string tablaAfectada,
            string registroId, object? valoresAnteriores, object? valoresNuevos)
        {
            await _real.RegistrarAsync(comercioId, usuarioId, accion, tablaAfectada, registroId, valoresAnteriores, valoresNuevos);
            throw new InvalidOperationException("Falla inyectada en la auditoría.");
        }
    }
}
