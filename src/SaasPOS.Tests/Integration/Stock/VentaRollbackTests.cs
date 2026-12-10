using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaasPOS.Application.DTOs;
using SaasPOS.Domain.Entities;

namespace SaasPOS.Tests.Integration.Stock;

/// <summary>
/// Spec integridad-stock-en-ventas, tarea 2.1: prueba de exploración de la condición del bug.
/// Una venta de dos líneas cuya segunda línea falla por falta de stock debe revertirse por completo.
/// Sobre el código actual DEBE FALLAR: el stock de la primera línea queda descontado.
/// **Validates: Requirements 1.1, 1.2, 6.1**
/// </summary>
[Collection("Postgres")]
public class VentaRollbackTests : IntegrationTestBase
{
    public VentaRollbackTests(PostgresFixture fixture) : base(fixture) { }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await CleanDatabaseAsync();
    }

    [DockerAvailableFact]
    public async Task CrearVenta_SegundaLineaSinStock_RevierteVentaYStockDeLaPrimeraLinea()
    {
        // Arrange: producto A con stock 10 y producto B sin stock, venta en negativo desactivada
        var (comercioId, sucursalId, usuarioId, productoAId, productoBId) = await SembrarEscenarioAsync();
        AuthenticateAs(usuarioId, comercioId, "Cajero");

        var request = new CrearVentaRequest(
            SucursalId: sucursalId,
            TipoComprobante: "Ticket Interno",
            ClienteId: null,
            Lineas: new List<LineaVentaRequest>
            {
                new(ProductoId: productoAId, Cantidad: 3),
                new(ProductoId: productoBId, Cantidad: 1)
            });

        // Act
        var response = await Client.PostAsJsonAsync("/api/tenants/ventas", request);

        // Assert: 409 con código STOCK_ERROR
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var cuerpo = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("STOCK_ERROR", cuerpo.GetProperty("code").GetString());

        await using var db = CreateDbContext();

        // Assert: no existe venta ni detalles
        Assert.Equal(0, await db.Ventas.IgnoreQueryFilters().CountAsync(v => v.ComercioId == comercioId));
        Assert.Equal(0, await db.DetalleVentas.IgnoreQueryFilters().CountAsync());

        // Assert: el stock de la primera línea no cambió
        var stockA = await db.StockSucursal.IgnoreQueryFilters()
            .FirstAsync(s => s.ProductoId == productoAId && s.SucursalId == sucursalId);
        Assert.Equal(10m, stockA.CantidadFisica);
    }

    /// <summary>
    /// Spec integridad-stock-en-ventas, tarea 2.3: prueba de reintento.
    /// Tras una venta fallida, al reponer el stock de la segunda línea y repetir la venta,
    /// la primera línea debe descontarse una sola vez (10 - 3 = 7).
    /// Sobre el código actual DEBE FALLAR: el intento fallido ya descontó 3 y el reintento descuenta otras 3.
    /// **Validates: Requirements 1.4**
    /// </summary>
    [DockerAvailableFact]
    public async Task CrearVenta_ReintentoTrasReponerStock_DescuentaLaPrimeraLineaUnaSolaVez()
    {
        // Arrange: producto A con stock 10 y producto B sin stock
        var (comercioId, sucursalId, usuarioId, productoAId, productoBId) = await SembrarEscenarioAsync();
        AuthenticateAs(usuarioId, comercioId, "Cajero");

        var request = new CrearVentaRequest(
            SucursalId: sucursalId,
            TipoComprobante: "Ticket Interno",
            ClienteId: null,
            Lineas: new List<LineaVentaRequest>
            {
                new(ProductoId: productoAId, Cantidad: 3),
                new(ProductoId: productoBId, Cantidad: 1)
            });

        // Act 1: primer intento, falla por falta de stock de B
        var primero = await Client.PostAsJsonAsync("/api/tenants/ventas", request);
        Assert.Equal(HttpStatusCode.Conflict, primero.StatusCode);

        // Se repone el stock de B
        await using (var dbRepone = CreateDbContext())
        {
            var stockB = await dbRepone.StockSucursal.IgnoreQueryFilters()
                .FirstAsync(s => s.ProductoId == productoBId && s.SucursalId == sucursalId);
            stockB.CantidadFisica = 5m;
            await dbRepone.SaveChangesAsync();
        }

        // Act 2: reintento de la misma venta
        var segundo = await Client.PostAsJsonAsync("/api/tenants/ventas", request);
        Assert.True(segundo.IsSuccessStatusCode, $"El reintento debía registrarse; estado {(int)segundo.StatusCode}");

        // Assert: la primera línea se descontó una sola vez
        await using var db = CreateDbContext();
        var stockA = await db.StockSucursal.IgnoreQueryFilters()
            .FirstAsync(s => s.ProductoId == productoAId && s.SucursalId == sucursalId);
        Assert.Equal(7m, stockA.CantidadFisica);
    }

    /// <summary>
    /// Spec integridad-stock-en-ventas, tarea 2.7: prueba de exploración con la política de venta en negativo activada.
    /// Venta de dos líneas: la primera de venta directa con stock suficiente y la segunda un Ensamblado sin receta
    /// (falla con "No recipe defined" antes de tocar stock, sin depender de la política).
    /// Debe responder 409 STOCK_ERROR, no crear venta y dejar intacto el stock de la primera línea.
    /// Sobre el código actual DEBE FALLAR: el stock de la primera línea queda descontado (10 → 7).
    /// Bar escolar: no se repite porque CrearVentaBarEscolar procesa un único producto y su único paso
    /// previo a guardar es el descuento de stock; no hay forma de forzar un fallo posterior al descuento
    /// sin modificar código de producción.
    /// **Validates: Requirements 1.7, 6.6**
    /// </summary>
    [DockerAvailableFact]
    public async Task CrearVenta_ConVentaEnNegativoActivada_EnsambladoSinReceta_RevierteStockDeLaPrimeraLinea()
    {
        // Arrange: producto A con stock 10 y un Ensamblado sin receta, política en negativo activada
        var (comercioId, sucursalId, usuarioId, productoAId, _) = await SembrarEscenarioAsync();

        int ensambladoId;
        await using (var dbSiembra = CreateDbContext())
        {
            dbSiembra.ConfiguracionesSucursal.Add(new ConfiguracionSucursal
            {
                SucursalId = sucursalId,
                EsBarEscolar = false,
                MostrarBotonCliente = false,
                PermiteVentaEnNegativo = true,
                ImpresionAutomaticaTicket = false
            });
            var ensamblado = CrearProducto(comercioId, "Ensamblado sin receta");
            ensamblado.TipoArticulo = "Ensamblado";
            dbSiembra.Productos.Add(ensamblado);
            await dbSiembra.SaveChangesAsync();
            ensambladoId = ensamblado.Id;
        }

        AuthenticateAs(usuarioId, comercioId, "Cajero");

        var request = new CrearVentaRequest(
            SucursalId: sucursalId,
            TipoComprobante: "Ticket Interno",
            ClienteId: null,
            Lineas: new List<LineaVentaRequest>
            {
                new(ProductoId: productoAId, Cantidad: 3),
                new(ProductoId: ensambladoId, Cantidad: 1)
            });

        // Act
        var response = await Client.PostAsJsonAsync("/api/tenants/ventas", request);

        // Assert: 409 con código STOCK_ERROR
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var cuerpo = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("STOCK_ERROR", cuerpo.GetProperty("code").GetString());

        await using var db = CreateDbContext();

        // Assert: no existe venta ni detalles
        Assert.Equal(0, await db.Ventas.IgnoreQueryFilters().CountAsync(v => v.ComercioId == comercioId));
        Assert.Equal(0, await db.DetalleVentas.IgnoreQueryFilters().CountAsync());

        // Assert: el stock de la primera línea no cambió
        var stockA = await db.StockSucursal.IgnoreQueryFilters()
            .FirstAsync(s => s.ProductoId == productoAId && s.SucursalId == sucursalId);
        Assert.Equal(10m, stockA.CantidadFisica);
    }

    /// <summary>
    /// Spec integridad-stock-en-ventas, tarea 2.6: prueba de exploración de notificaciones.
    /// Venta de dos líneas: la primera deja CantidadFisica (0) por debajo de StockMinimo (1) y la segunda
    /// falla por falta de stock (venta en negativo desactivada). Debe responder 409 STOCK_ERROR y no dejar
    /// ninguna notificación de stock bajo ni correo encolado creados por esa venta.
    /// Sobre el código actual DEBE FALLAR: la notificación (y el correo al Gerente) quedan creados
    /// porque NotificationService guarda en su propio SaveChanges, fuera de cualquier transacción de venta.
    /// **Validates: Requirements 4.1**
    /// </summary>
    [DockerAvailableFact]
    public async Task CrearVenta_FallaTrasCruzarStockMinimo_NoDejaNotificacionNiCorreoDeStockBajo()
    {
        // Arrange: producto A con stock 10 (mínimo 1) y B sin stock; hay un Gerente que recibiría el correo
        var (comercioId, sucursalId, usuarioId, productoAId, productoBId) = await SembrarEscenarioAsync();

        await using (var dbSiembra = CreateDbContext())
        {
            dbSiembra.Usuarios.Add(new Usuario
            {
                ComercioId = comercioId,
                SucursalId = sucursalId,
                Nombre = "Gerente Test",
                Email = $"gerente-{Guid.NewGuid():N}@test.com",
                PasswordHash = "$2a$12$dummyhashforintegrationtests1234567890123456789",
                Rol = "Gerente",
                Activo = true
            });
            await dbSiembra.SaveChangesAsync();
        }

        AuthenticateAs(usuarioId, comercioId, "Cajero");

        // La primera línea vende las 10 unidades: 0 < StockMinimo (1) cruza el mínimo
        var request = new CrearVentaRequest(
            SucursalId: sucursalId,
            TipoComprobante: "Ticket Interno",
            ClienteId: null,
            Lineas: new List<LineaVentaRequest>
            {
                new(ProductoId: productoAId, Cantidad: 10),
                new(ProductoId: productoBId, Cantidad: 1)
            });

        // Act
        var response = await Client.PostAsJsonAsync("/api/tenants/ventas", request);

        // Assert: 409 con código STOCK_ERROR
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var cuerpo = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("STOCK_ERROR", cuerpo.GetProperty("code").GetString());

        await using var db = CreateDbContext();

        // Assert: no queda notificación de stock bajo creada por la venta fallida
        var notificaciones = await db.Notificaciones.IgnoreQueryFilters()
            .CountAsync(n => n.ComercioId == comercioId && n.TipoNotificacion == "StockBajo");
        Assert.True(notificaciones == 0,
            $"No debía quedar notificación de stock bajo; se encontraron {notificaciones}");

        // Assert: no queda correo de stock bajo encolado
        var correos = await db.ColaCorreos.IgnoreQueryFilters()
            .CountAsync(c => c.ComercioId == comercioId && c.Asunto == "Alerta: Stock bajo");
        Assert.True(correos == 0,
            $"No debía quedar correo de stock bajo encolado; se encontraron {correos}");
    }

    /// <summary>
    /// Siembra comercio, sucursal, cajero y dos productos de venta directa:
    /// A con stock 10 y B con stock 0. PermiteVentaEnNegativo = false.
    /// </summary>
    private async Task<(int comercioId, int sucursalId, int usuarioId, int productoAId, int productoBId)> SembrarEscenarioAsync()
    {
        await using var context = CreateDbContext();

        var plan = new Plan { Nombre = "Plan Test", Precio = 30m, LimiteUsuarios = 10, LimiteAtributos = 5 };
        context.Planes.Add(plan);
        await context.SaveChangesAsync();

        var comercio = new Comercio
        {
            Ruc = $"TEST{Guid.NewGuid():N}"[..13],
            RazonSocial = "Comercio Test Rollback",
            PlanId = plan.Id,
            UsaFacturacionSRI = false,
            Activo = true,
            FechaRegistro = DateTime.UtcNow
        };
        context.Comercios.Add(comercio);
        await context.SaveChangesAsync();

        context.ConfiguracionesComercio.Add(new ConfiguracionComercio
        {
            ComercioId = comercio.Id,
            EsBarEscolar = false,
            MostrarBotonCliente = false,
            PermiteVentaEnNegativo = false,
            ImpresionAutomaticaTicket = false
        });
        context.ConfiguracionesComprobante.Add(new ConfiguracionComprobante
        {
            ComercioId = comercio.Id,
            TipoComprobante = "Ticket Digital",
            Habilitado = true,
            FechaCreacion = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var sucursal = new Sucursal
        {
            ComercioId = comercio.Id,
            Nombre = "Sucursal Central",
            Direccion = "Calle Principal 123",
            Telefono = "0991234567",
            SerieFacturacion = "001-001"
        };
        context.Sucursales.Add(sucursal);
        await context.SaveChangesAsync();

        var usuario = new Usuario
        {
            ComercioId = comercio.Id,
            SucursalId = sucursal.Id,
            Nombre = "Cajero Test",
            Email = $"cajero-{Guid.NewGuid():N}@test.com",
            PasswordHash = "$2a$12$dummyhashforintegrationtests1234567890123456789",
            Rol = "Cajero",
            Activo = true
        };
        context.Usuarios.Add(usuario);

        var productoA = CrearProducto(comercio.Id, "Producto A");
        var productoB = CrearProducto(comercio.Id, "Producto B");
        context.Productos.AddRange(productoA, productoB);
        await context.SaveChangesAsync();

        context.StockSucursal.AddRange(
            new StockSucursal { ProductoId = productoA.Id, SucursalId = sucursal.Id, CantidadFisica = 10m, StockMinimo = 1 },
            new StockSucursal { ProductoId = productoB.Id, SucursalId = sucursal.Id, CantidadFisica = 0m, StockMinimo = 1 });
        await context.SaveChangesAsync();

        return (comercio.Id, sucursal.Id, usuario.Id, productoA.Id, productoB.Id);
    }

    private static Producto CrearProducto(int comercioId, string nombre) => new()
    {
        ComercioId = comercioId,
        Nombre = nombre,
        TipoArticulo = "Venta Directa",
        ManejaStock = true,
        PrecioLista = 5.50m,
        PrecioMinimo = 4.00m,
        CostoProduccion = 3.00m
    };
}
