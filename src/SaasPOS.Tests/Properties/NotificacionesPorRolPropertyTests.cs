using System.Reflection;
using System.Security.Claims;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using SaasPOS.Api.Controllers.Tenants;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.Helpers;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;

namespace SaasPOS.Tests.Properties;

// Feature: control-acceso-por-rol-en-rutas, Property 7 y Property 13

/// <summary>
/// Pruebas de propiedades del filtro de notificaciones por rol y tipo.
/// </summary>
public class NotificacionesPorRolPropertyTests
{
    private const int MiComercio = 1;
    private const int OtroComercio = 2;

    private static readonly string[] Roles = { "Dueño", "Gerente", "Supervisor", "Cajero", "Bodeguero" };

    /// <summary>Tipos emitidos por el sistema más tipos desconocidos.</summary>
    private static readonly string[] PoolTipos =
    {
        TiposNotificacion.StockBajo, TiposNotificacion.PagoProximo, TiposNotificacion.Mora,
        TiposNotificacion.TrialPorExpirar, TiposNotificacion.TrialUrgente, TiposNotificacion.TrialExpirado,
        "TipoDesconocido", ""
    };

    /// <summary>Tipos emitidos, obtenidos por reflexión de las constantes compartidas con los emisores.</summary>
    private static IReadOnlyList<string> TiposEmitidos() =>
        typeof(TiposNotificacion)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

    private static (AppDbContext db, NotificacionesController controller) Crear(string rol)
    {
        var tenant = new Mock<ITenantContext>();
        tenant.Setup(t => t.ComercioId).Returns(MiComercio);
        tenant.Setup(t => t.IsSuperAdmin).Returns(false);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new AppDbContext(options, tenant.Object);

        var servicio = new NotificationService(db, new Mock<IEmailService>().Object);
        var controller = new NotificacionesController(servicio, tenant.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.Role, rol) }, "Test"))
                }
            }
        };
        return (db, controller);
    }

    /// <summary>
    /// **Property 7: Filtro de notificaciones por rol.**
    /// GET devuelve solo las pendientes del comercio con tipo visible para el rol; PATCH sobre
    /// un tipo no visible o de otro comercio responde 404 NOT_FOUND sin modificar la notificación.
    /// **Validates: Requirements 8.1, 8.4**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool FiltroPorRol_GetYPatch_RespetanTiposVisiblesYComercio(
        NonNegativeInt rolSemilla, NonEmptyArray<NonNegativeInt> semillas)
    {
        var rol = Roles[rolSemilla.Get % Roles.Length];
        var visibles = FiltroNotificaciones.TiposVisiblesPara(rol);
        var (db, controller) = Crear(rol);
        using var _ = db;

        // Cada semilla define tipo, comercio (propio u otro) y si ya estaba leída.
        var sembradas = semillas.Get.Select(s => new Notificacion
        {
            ComercioId = (s.Get / PoolTipos.Length) % 2 == 0 ? MiComercio : OtroComercio,
            Titulo = "t",
            Mensaje = "m",
            TipoNotificacion = PoolTipos[s.Get % PoolTipos.Length],
            Leida = (s.Get / (PoolTipos.Length * 2)) % 4 == 0,
            FechaEmision = DateTime.UtcNow
        }).ToList();
        db.Notificaciones.AddRange(sembradas);
        db.SaveChanges();

        // GET: solo las pendientes del comercio con tipo visible.
        var esperadas = sembradas
            .Where(n => n.ComercioId == MiComercio && !n.Leida && visibles.Contains(n.TipoNotificacion))
            .Select(n => n.Id).OrderBy(i => i).ToList();
        var ok = (OkObjectResult)controller.GetPendientes().GetAwaiter().GetResult();
        var lista = (NotificacionListResponse)ok.Value!;
        var obtenidas = lista.Notificaciones.Select(n => n.Id).OrderBy(i => i).ToList();
        if (!esperadas.SequenceEqual(obtenidas) || lista.TotalPendientes != esperadas.Count)
            return false;

        // PATCH sobre cada notificación.
        foreach (var n in sembradas)
        {
            // Valor real en BD ANTES del PATCH (sin filtro de tenant: las de otro comercio quedan ocultas).
            var leidaAntes = db.Notificaciones.AsNoTracking().IgnoreQueryFilters()
                .Single(x => x.Id == n.Id).Leida;
            var resultado = controller.MarcarLeida(n.Id).GetAwaiter().GetResult();
            var permitida = n.ComercioId == MiComercio && visibles.Contains(n.TipoNotificacion);
            // Relectura real en BD, ignorando el filtro global de tenant.
            var enBd = db.Notificaciones.AsNoTracking().IgnoreQueryFilters().Single(x => x.Id == n.Id);

            if (permitida)
            {
                if (resultado is not NoContentResult || !enBd.Leida) return false;
            }
            else
            {
                if (resultado is not NotFoundObjectResult nf) return false;
                var codigo = nf.Value!.GetType().GetProperty("code")!.GetValue(nf.Value) as string;
                if (codigo != "NOT_FOUND") return false;
                if (enBd.Leida != leidaAntes) return false; // no se modifica
            }
        }

        return true;
    }

    /// <summary>
    /// **Property 13: Toda notificación emitida tiene audiencia declarada.**
    /// Falla nombrando el tipo emitido sin audiencia. Un tipo desconocido no es visible para ningún rol.
    /// **Validates: Requirements 8.6, 8.7**
    /// </summary>
    [Fact]
    public void TodoTipoEmitido_TieneAudienciaDeclarada()
    {
        var emitidos = TiposEmitidos();
        Assert.NotEmpty(emitidos);

        var sinAudiencia = emitidos
            .Where(t => !Roles.Any(r => FiltroNotificaciones.TiposVisiblesPara(r).Contains(t)))
            .ToList();

        Assert.True(sinAudiencia.Count == 0,
            "Tipos de notificación emitidos sin audiencia declarada: " + string.Join(", ", sinAudiencia.Select(t => $"\"{t}\"")));
    }

    /// <summary>
    /// **Property 13 (tipos desconocidos): deny-by-default.**
    /// **Validates: Requirements 8.6, 8.7**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool TipoDesconocido_NoEsVisibleParaNingunRol(NonEmptyString tipo, NonNegativeInt rolSemilla)
    {
        if (TiposEmitidos().Contains(tipo.Get)) return true; // solo se evalúan tipos no declarados

        var rolesPrueba = Roles.Concat(new[] { "SuperAdmin", "RolInexistente", "" });
        return rolesPrueba.All(r => !FiltroNotificaciones.TiposVisiblesPara(r).Contains(tipo.Get))
            && !FiltroNotificaciones.TiposVisiblesPara(null).Contains(tipo.Get);
    }

    /// <summary>Ejemplos fijos de la tabla de audiencias (Requisitos 8.2, 8.3, 8.6).</summary>
    [Theory]
    [InlineData("Dueño", 6)]
    [InlineData("Gerente", 6)]
    [InlineData("Bodeguero", 1)]
    [InlineData("Supervisor", 0)]
    [InlineData("Cajero", 0)]
    public void TiposVisiblesPara_CoincideConLaTabla(string rol, int cantidad)
    {
        Assert.Equal(cantidad, FiltroNotificaciones.TiposVisiblesPara(rol).Count);
        if (rol == "Bodeguero")
            Assert.Contains(TiposNotificacion.StockBajo, FiltroNotificaciones.TiposVisiblesPara(rol));
    }
}
