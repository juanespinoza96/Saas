using Microsoft.EntityFrameworkCore;
using Moq;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;

namespace SaasPOS.Tests.Integration;

/// <summary>
/// Montaje común de las pruebas de stock sobre PostgreSQL real (contenedor compartido de PostgresFixture).
/// Cada llamada a <see cref="Sembrar"/> reserva un bloque de identificadores único, de modo que las
/// iteraciones de FsCheck y las pruebas de la colección no chocan entre sí aunque compartan base.
/// </summary>
public static class StockPgHarness
{
    // Los identificadores generados por las secuencias de la base empiezan en 1; este bloque queda muy por encima.
    private const int BaseInicial = 1_000_000;
    private const int TamanoBloque = 1000;
    private static int _contador;

    /// <summary>Datos sembrados para un escenario: todos los Ids son únicos para el escenario.</summary>
    public sealed record Escenario(int ComercioId, int SucursalId, int PlanId, int BloqueBase);

    /// <summary>
    /// Crea un DbContext SIN estrategia de reintentos: StockService abre transacciones de usuario
    /// (ensamblado) y EnableRetryOnFailure las rechazaría con InvalidOperationException.
    /// </summary>
    public static AppDbContext CrearContexto(PostgresFixture fixture, int comercioId)
    {
        var tenantMock = new Mock<ITenantContext>();
        tenantMock.Setup(t => t.ComercioId).Returns(comercioId);
        tenantMock.Setup(t => t.IsSuperAdmin).Returns(true);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options;

        return new AppDbContext(options, tenantMock.Object);
    }

    /// <summary>
    /// Siembra Plan, Comercio, Sucursal y ConfiguracionSucursal con identificadores únicos.
    /// Los productos del escenario deben usar Ids dentro de [BloqueBase, BloqueBase + 999].
    /// </summary>
    /// <param name="permiteNegativo">null = sin fila en ConfiguracionesSucursal.</param>
    public static (AppDbContext db, Escenario esc) Sembrar(PostgresFixture fixture, bool? permiteNegativo)
    {
        var bloque = BaseInicial + Interlocked.Increment(ref _contador) * TamanoBloque;
        var esc = new Escenario(bloque, bloque, bloque, bloque);

        var db = CrearContexto(fixture, esc.ComercioId);

        db.Planes.Add(new Plan { Id = esc.PlanId, Nombre = "Básico", Precio = 10m, LimiteUsuarios = 5, LimiteAtributos = 2 });
        db.Comercios.Add(new Comercio
        {
            Id = esc.ComercioId,
            Ruc = $"T{esc.ComercioId}", // RUC único (índice único ix_comercios_ruc)
            RazonSocial = "Test",
            PlanId = esc.PlanId,
            FechaRegistro = DateTime.UtcNow
        });
        db.Sucursales.Add(new Sucursal { Id = esc.SucursalId, ComercioId = esc.ComercioId, Nombre = "Sucursal 1" });
        if (permiteNegativo.HasValue)
            db.ConfiguracionesSucursal.Add(new ConfiguracionSucursal { SucursalId = esc.SucursalId, PermiteVentaEnNegativo = permiteNegativo.Value });
        db.SaveChanges();

        return (db, esc);
    }
}
