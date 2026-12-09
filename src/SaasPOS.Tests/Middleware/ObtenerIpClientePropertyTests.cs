// Feature: rate-limiting-diferenciado, Property 2: Extracción de IP desde X-Forwarded-For
using System.Net;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.AspNetCore.Http;
using SaasPOS.Api.Middleware;

namespace SaasPOS.Tests.Middleware;

/// <summary>
/// Property 2: Extracción de IP desde X-Forwarded-For
/// Validates: Requirements 1.4
/// Para cualquier cadena de IPs separadas por comas en X-Forwarded-For, ObtenerIpCliente
/// debe retornar exactamente la primera IP (sin espacios sobrantes). Sin header (ausente o vacío) usa
/// RemoteIpAddress; si éste es null retorna "unknown".
/// </summary>
public class ObtenerIpClientePropertyTests
{
    /// <summary>Generador de direcciones IPv4 en formato texto.</summary>
    private static Arbitrary<string> IpArb() =>
        Gen.Choose(0, 255).Four()
            .Select(t => $"{t.Item1}.{t.Item2}.{t.Item3}.{t.Item4}")
            .ToArbitrary();

    /// <summary>Generador de espacios (0 a 3) para colocar alrededor de cada IP.</summary>
    private static Gen<string> Espacios() =>
        Gen.Choose(0, 3).Select(n => new string(' ', n));

    private static DefaultHttpContext CrearContexto(string? xff, IPAddress? remota)
    {
        var context = new DefaultHttpContext();
        if (xff is not null)
            context.Request.Headers["X-Forwarded-For"] = xff;
        context.Connection.RemoteIpAddress = remota;
        return context;
    }

    [Property(MaxTest = 100)]
    public Property Propiedad2_ConCadenaDeIps_RetornaPrimeraIpTrimmed()
    {
        // Lista de 1..6 IPs, cada una con espacios aleatorios alrededor
        var gen = from ips in Gen.NonEmptyListOf(IpArb().Generator)
                  let lista = ips.Take(6).ToList()
                  from pads in Gen.ListOf(lista.Count * 2, Espacios())
                  select (lista, pads: pads.ToList());

        return Prop.ForAll(gen.ToArbitrary(), datos =>
        {
            var (lista, pads) = datos;
            var partes = lista.Select((ip, i) => pads[i * 2] + ip + pads[i * 2 + 1]);
            var header = string.Join(",", partes);
            var context = CrearContexto(header, IPAddress.Parse("203.0.113.9"));

            return RateLimitHelpers.ObtenerIpCliente(context) == lista[0];
        });
    }

    [Property(MaxTest = 100)]
    public Property Propiedad2_SinHeaderOVacio_UsaRemoteIpAddress()
    {
        var gen = from ip in IpArb().Generator
                  from vacio in Gen.Elements<string?>(null, "")
                  select (ip, vacio);

        return Prop.ForAll(gen.ToArbitrary(), datos =>
        {
            var (ip, vacio) = datos;
            var context = CrearContexto(vacio, IPAddress.Parse(ip));

            return RateLimitHelpers.ObtenerIpCliente(context) == ip;
        });
    }

    [Property(MaxTest = 100)]
    public Property Propiedad2_SinHeaderYRemoteIpNull_RetornaUnknown()
    {
        return Prop.ForAll(
            Gen.Elements<string?>(null, "").ToArbitrary(),
            vacio =>
            {
                var context = CrearContexto(vacio, null);
                return RateLimitHelpers.ObtenerIpCliente(context) == "unknown";
            });
    }
}
