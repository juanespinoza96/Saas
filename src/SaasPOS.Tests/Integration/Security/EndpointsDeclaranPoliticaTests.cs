using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SaasPOS.Api.Security;
using SaasPOS.Application.Interfaces;
using SaasPOS.Infrastructure.Data;

namespace SaasPOS.Tests.Integration.Security;

/// <summary>
/// Prueba de contrato deny-by-default.
/// **Property 8: Todo endpoint declara política**
/// Para cualquier endpoint de /api/tenants/** y /api/admin/**, existe una política con nombre
/// o una excepción documentada en <see cref="ListaBlancaTenantAccess"/>.
/// **Validates: Requirements 10.1, 10.2, 10.3, 10.5, 5.4**
/// </summary>
public class EndpointsDeclaranPoliticaTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;

    public EndpointsDeclaranPoliticaTests()
    {
        // Entorno Testing con base en memoria: solo se inspeccionan los endpoints, no hay peticiones.
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    var dbDescriptor = services.SingleOrDefault(
                        d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
                    if (dbDescriptor != null)
                        services.Remove(dbDescriptor);

                    services.AddDbContext<AppDbContext>((sp, options) =>
                    {
                        _ = sp.GetRequiredService<ITenantContext>();
                        options.UseInMemoryDatabase($"ContratoPoliticas_{Guid.NewGuid()}");
                    });

                    // Sin servicios en segundo plano: no aportan nada a esta prueba.
                    services.RemoveAll(typeof(IHostedService));
                });
            });
    }

    public void Dispose() => _factory.Dispose();

    /// <summary>Resumen de un endpoint de las rutas protegidas.</summary>
    private sealed record Info(
        string Verbo,
        string Ruta,
        IReadOnlyList<IAuthorizeData> Autorizacion,
        bool AnonimoExplicito)
    {
        public string Nombre => $"{Verbo} {Ruta}";
    }

    /// <summary>Lee EndpointDataSource y devuelve los endpoints de /api/tenants/** y /api/admin/**.</summary>
    private List<Info> ObtenerEndpoints()
    {
        var fuente = _factory.Services.GetRequiredService<EndpointDataSource>();
        var resultado = new List<Info>();

        foreach (var endpoint in fuente.Endpoints.OfType<RouteEndpoint>())
        {
            var ruta = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            var protegida =
                ruta.StartsWith("/api/tenants/", StringComparison.OrdinalIgnoreCase) ||
                ruta.Equals("/api/tenants", StringComparison.OrdinalIgnoreCase) ||
                ruta.StartsWith("/api/admin/", StringComparison.OrdinalIgnoreCase) ||
                ruta.Equals("/api/admin", StringComparison.OrdinalIgnoreCase);
            if (!protegida) continue;

            var verbos = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? new[] { "*" };
            var autorizacion = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().ToList();
            var anonimo = endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null;

            foreach (var verbo in verbos)
                resultado.Add(new Info(verbo.ToUpperInvariant(), ruta, autorizacion, anonimo));
        }

        return resultado;
    }

    private static bool Coincide(EntradaListaBlanca entrada, Info info) =>
        string.Equals(entrada.Verbo, info.Verbo, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(entrada.Ruta, info.Ruta, StringComparison.OrdinalIgnoreCase);

    private static bool EnLista(IReadOnlyList<EntradaListaBlanca> lista, Info info) =>
        lista.Any(e => Coincide(e, info));

    [Fact]
    public void Todo_endpoint_protegido_declara_politica_con_nombre()
    {
        var endpoints = ObtenerEndpoints();
        Assert.NotEmpty(endpoints); // Garantiza que la inspección realmente encontró controladores.

        var fallos = new List<string>();

        foreach (var info in endpoints)
        {
            // Excepción [AllowAnonymous] documentada.
            if (info.AnonimoExplicito)
            {
                if (!EnLista(ListaBlancaTenantAccess.AllowAnonymous, info))
                    fallos.Add($"{info.Nombre}: [AllowAnonymous] fuera de la lista de excepciones.");
                continue;
            }

            // Req 10.5: ningún endpoint con Roles = "..." (sin excepciones).
            var conRoles = info.Autorizacion.Where(a => !string.IsNullOrWhiteSpace(a.Roles)).ToList();
            if (conRoles.Count > 0)
            {
                fallos.Add($"{info.Nombre}: usa Roles = \"{string.Join(" | ", conRoles.Select(a => a.Roles))}\" en lugar de una política con nombre.");
                continue;
            }

            var politicas = info.Autorizacion
                .Select(a => a.Policy)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct()
                .ToList();

            // Req 10.1: debe existir al menos una política con nombre.
            if (politicas.Count == 0)
            {
                fallos.Add($"{info.Nombre}: no declara ninguna política con nombre.");
                continue;
            }

            // Req 10.2/10.3: solo TenantAccess exige figurar en la lista blanca.
            var soloTenantAccess = politicas.All(p => p == Policies.TenantAccess);
            if (soloTenantAccess && !EnLista(ListaBlancaTenantAccess.TenantAccess, info))
                fallos.Add($"{info.Nombre}: usa solo TenantAccess y no figura en la lista blanca.");
        }

        Assert.True(fallos.Count == 0,
            "Endpoints que incumplen el contrato deny-by-default:" + Environment.NewLine +
            string.Join(Environment.NewLine, fallos.Select(f => " - " + f)));
    }

    [Fact]
    public void Las_listas_no_tienen_entradas_obsoletas_ni_sin_justificacion()
    {
        var endpoints = ObtenerEndpoints();
        var problemas = new List<string>();

        void Revisar(string nombreLista, IReadOnlyList<EntradaListaBlanca> lista)
        {
            foreach (var entrada in lista)
            {
                if (string.IsNullOrWhiteSpace(entrada.Justificacion))
                    problemas.Add($"{nombreLista}: {entrada.Verbo} {entrada.Ruta} sin justificación.");
                if (!endpoints.Any(e => Coincide(entrada, e)))
                    problemas.Add($"{nombreLista}: {entrada.Verbo} {entrada.Ruta} no existe como endpoint (entrada obsoleta).");
            }
        }

        Revisar(nameof(ListaBlancaTenantAccess.TenantAccess), ListaBlancaTenantAccess.TenantAccess);
        Revisar(nameof(ListaBlancaTenantAccess.AllowAnonymous), ListaBlancaTenantAccess.AllowAnonymous);

        Assert.True(problemas.Count == 0, string.Join(Environment.NewLine, problemas));
    }
}
