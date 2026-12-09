using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Moq;
using SaasPOS.Api.Services;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Configuration;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;

namespace SaasPOS.Tests.Properties;

/// <summary>
/// Pruebas basadas en propiedades del spec configuracion-por-sucursal, tarea 2.3:
/// claim <c>sucursal_id</c> en el JWT (AuthService) y lectura en <see cref="TenantContext"/>.
/// </summary>
public class SucursalClaimPropertyTests
{
    private const string Password = "Abc-123";

    private static readonly JwtSettings Settings = new()
    {
        SecretKey = "ThisIsATestSecretKeyThatIsLongEnoughForHmacSha256Algorithm!!",
        Issuer = "test-issuer",
        Audience = "test-audience",
        ExpirationMinutes = 60,
        InactivityMinutesByRole = new Dictionary<string, int> { ["Cajero"] = 60 },
        InactivityMinutesDefault = 60,
    };

    // Login real sobre EF InMemory y devuelve el JWT decodificado.
    private static JwtSecurityToken LoginYLeerJwt(int comercioId, int? sucursalId)
    {
        var tenant = new Mock<ITenantContext>();
        tenant.Setup(t => t.IsSuperAdmin).Returns(true);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var db = new AppDbContext(options, tenant.Object);

        var usuario = new Usuario
        {
            ComercioId = comercioId,
            SucursalId = sucursalId,
            Nombre = "Usuario prop",
            Email = $"prop-{Guid.NewGuid():N}@test.com",
            PasswordHash = AuthService.HashPassword(Password),
            Rol = "Cajero",
            Activo = true,
        };
        db.Usuarios.Add(usuario);
        db.SaveChanges();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PASSWORD_RECOVERY_ENCRYPTION_KEY"] = "clave-de-prueba-sucursal-claim-32bytes+++++++++++++++",
            })
            .Build();

        var servicio = new AuthService(
            db,
            Options.Create(Settings),
            new Mock<IJtiBlocklist>().Object,
            new AesPasswordEncryptionService(configuration),
            new Mock<IAuditService>().Object);

        var resultado = servicio.LoginAsync(usuario.Email, Password).GetAwaiter().GetResult();
        if (!resultado.Success) throw new InvalidOperationException("Login falló en la prueba.");
        return new JwtSecurityTokenHandler().ReadJwtToken(resultado.Token);
    }

    private static TenantContext CrearTenantContext(params Claim[] claims)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"))
        };
        return new TenantContext(new HttpContextAccessor { HttpContext = http });
    }

    /// <summary>
    /// Feature: configuracion-por-sucursal, Property 14: JWT includes sucursal_id for users with assignment.
    /// **Validates: Requirements 9.1, 9.2**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool JwtIncludesSucursalIdForUsersWithAssignment(PositiveInt comercioId, PositiveInt sucursalId, bool tieneSucursal)
    {
        int? asignada = tieneSucursal ? sucursalId.Get : null;
        var jwt = LoginYLeerJwt(comercioId.Get, asignada);
        var claims = jwt.Claims.Where(c => c.Type == "sucursal_id").ToList();

        // Con asignación: un único claim con el entero; sin asignación: se omite.
        return asignada.HasValue
            ? claims.Count == 1 && int.TryParse(claims[0].Value, out var v) && v == asignada.Value
            : claims.Count == 0;
    }

    /// <summary>
    /// Feature: configuracion-por-sucursal, Property 15: ITenantContext.SucursalId parses claim correctly.
    /// **Validates: Requirements 9.3**
    /// </summary>
    [Property(MaxTest = 100)]
    public bool TenantContextSucursalIdParsesClaim(int sucursalId, bool incluirClaim)
    {
        var ctx = incluirClaim
            ? CrearTenantContext(new Claim("comercio_id", "1"), new Claim("sucursal_id", sucursalId.ToString()))
            : CrearTenantContext(new Claim("comercio_id", "1"));

        return incluirClaim ? ctx.SucursalId == sucursalId : ctx.SucursalId is null;
    }
}
