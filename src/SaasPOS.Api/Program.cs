using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using SaasPOS.Api.Security;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using SaasPOS.Api.Middleware;
using SaasPOS.Application.Interfaces;
using SaasPOS.Api.Services;
using SaasPOS.Infrastructure.Configuration;
using SaasPOS.Infrastructure.Data;
using SaasPOS.Infrastructure.Services;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ── Database ─────────────────────────────────────────────────────────────────
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(config.GetConnectionString("DefaultConnection")));

// ── Tenant Context (Scoped — se llena por petición desde los claims del JWT) ───────────
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<TenantContextAccessor>();
builder.Services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContextAccessor>());

// ── Auth Service ──────────────────────────────────────────────────────────────
builder.Services.Configure<JwtSettings>(config.GetSection(JwtSettings.SectionName));
// Cifrado AES-256 de la contraseña temporal de recuperación; requerido por AuthService (Req 4.5).
builder.Services.AddScoped<IPasswordEncryptionService, AesPasswordEncryptionService>();
builder.Services.AddScoped<IAuthService, AuthService>();

// ── Subscription Guard (aplicación de límites del plan) ───────────────────────────────
builder.Services.AddScoped<ISubscriptionGuard, SubscriptionGuard>();

// ── Role Validator (aplicación de roles por plan) ───────────────────────────────
builder.Services.AddScoped<IRoleValidator, RoleValidator>();

// ── Audit Service (Req 6.7: bitácora de auditoría de cambios de producto) ────────────────────
builder.Services.AddScoped<IAuditService, AuditService>();

// ── Alta del Dueño desde el SuperAdmin (sin SubscriptionGuard ni límites del plan) ─────────
builder.Services.AddScoped<IAltaDuenoService, AltaDuenoService>();

// ── Security Audit Service (Req 3.4, 3.7: registro de eventos de seguridad) ─────────────
builder.Services.AddScoped<ISecurityAuditService, SecurityAuditService>();

// ── Security Settings (protección SSRF + configuración de CSP, Req 3.1, 3.2) ────
builder.Services.Configure<SecuritySettings>(config.GetSection(SecuritySettings.SectionName));
builder.Services.AddSingleton<IUrlValidationService, UrlValidationService>();

// ── Configuracion Sucursal Service (configuración por sucursal) ─────────────────
builder.Services.AddScoped<IConfiguracionSucursalService, ConfiguracionSucursalService>();

// ── Comprobantes Config Service (Req 6.x: tipos de respaldo comercial) ────────
builder.Services.AddScoped<IComprobantesConfigService, ComprobantesConfigService>();

// ── Stock Service (Req 7.x: gestión de stock) ─────────────────────────────────
builder.Services.AddScoped<IStockService, StockService>();

// ── Notification Service (Req 7.7: notificaciones de stock bajo) ───────────────────
builder.Services.AddScoped<INotificationService, NotificationService>();

// ── Email Service (Req 14.5, 19.11, 19.12: cola de correo persistente) ────────────
builder.Services.Configure<SaasPOS.Infrastructure.Configuration.SmtpSettings>(
    config.GetSection(SaasPOS.Infrastructure.Configuration.SmtpSettings.SectionName));
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddTransient<ISmtpClient, SmtpEmailClient>();
builder.Services.AddHostedService<EmailProcessorBackgroundService>();

// ── Billing Service (Req 19.x: facturación de suscripciones) ──────────────────────────
builder.Services.AddScoped<IBillingService, BillingService>();
builder.Services.AddHostedService<BillingCutBackgroundService>();

// ── Trial Service (prueba gratuita de 15 días) ────────────────────────────────
builder.Services.AddScoped<ITrialService, TrialService>();

// ── Password Recovery Cleanup (Req 7.1: barrido periódico de solicitudes expiradas) ─
// Servicio en segundo plano que elimina/expira solicitudes de recuperación vencidas cada 15 min.
builder.Services.AddHostedService<PasswordRecoveryCleanupBackgroundService>();

// ── JTI Revocation Cleanup (Req 10.5: barrido periódico de tokens JWT revocados vencidos) ─
// Servicio en segundo plano que elimina de JtiRevocados las filas ya vencidas cada 30 min,
// manteniendo acotada la tabla de revocación de JTI individual (estado de seguridad global).
builder.Services.AddHostedService<JtiRevocadoCleanupBackgroundService>();

// ── Report Engine (Req 13.x: generación y exportación de reportes) ────────────────────
builder.Services.AddScoped<IReportEngine, ReportEngine>();

// ── SRI Service (Req 11.x: facturación electrónica) ──────────────────────────────
builder.Services.AddHttpClient<ISRIService, SRIService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});

// ── Timezone Service (Singleton — conversión centralizada de zona horaria) ─────
builder.Services.AddSingleton<ITimezoneService, TimezoneService>();

// ── Timezone Resolver (Scoped — resuelve zona horaria por request) ──────────────
builder.Services.AddScoped<ITimezoneResolver, TimezoneResolver>();

// ── IP Blocking Service (Singleton — protección contra DDoS, Req 23.6) ───────────────
builder.Services.AddSingleton<IIpBlockingService, IpBlockingService>();

// ── JTI Blocklist (Singleton — el estado debe persistir entre peticiones) ─────────────
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<JtiBlocklist>();
builder.Services.AddSingleton<IJtiBlocklist>(sp => sp.GetRequiredService<JtiBlocklist>());

// ── Account Lockout (Singleton — Req 23.8: protección contra fuerza bruta) ────────────
builder.Services.AddSingleton<IAccountLockoutService, AccountLockoutService>();

// ── Login Attempt Tracker (Singleton — Req 4.5, 4.6, 4.7: intentos restantes) ─
builder.Services.AddSingleton<ILoginAttemptTracker, LoginAttemptTracker>();

// ── NVIDIA AI Service (Req 1.2, 1.4, 1.7, 3.2) ──────────────────────────────
builder.Services.Configure<NvidiaAISettings>(config.GetSection(NvidiaAISettings.SectionName));
builder.Services.AddHttpClient("NvidiaAI", client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddScoped<IAIService, NvidiaAIService>();

// ── Chat Business Intelligence Service (Req 7.5, 7.6, 7.7) ───────────────────
builder.Services.AddScoped<IChatBusinessIntelligenceService, ChatBusinessIntelligenceService>();

// ── JWT Authentication ────────────────────────────────────────────────────────
var jwtSection = config.GetSection("JwtSettings");
var secretKey = jwtSection["SecretKey"] ?? throw new InvalidOperationException("JwtSettings:SecretKey is required.");
var issuer = jwtSection["Issuer"] ?? "saas-pos-api";
var audience = jwtSection["Audience"] ?? "saas-pos-clients";

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Evita que .NET remapee los claims del JWT (p. ej., "role" → URI larga ClaimTypes.Role).
        // Nuestro middleware lee los claims por sus nombres cortos originales.
        options.MapInboundClaims = false;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = issuer,
            ValidAudience = audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey)),
            ClockSkew = TimeSpan.Zero,
            RoleClaimType = "role",
            NameClaimType = "sub"
        };
    });

// ── Authorization Policies (RBAC) ─────────────────────────────────────────────
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("TenantAccess", policy =>
        policy.RequireRole("Cajero", "Gerente", "Dueño", "Supervisor", "Bodeguero"));

    options.AddPolicy("CanManageProducts", policy =>
        policy.RequireRole("Gerente", "Dueño"));

    options.AddPolicy("CanManageUsers", policy =>
        policy.RequireRole("Gerente", "Dueño"));

    options.AddPolicy("CanManageSucursales", policy =>
        policy.RequireRole("Gerente", "Dueño"));

    options.AddPolicy("CanSell", policy =>
        policy.RequireRole("Cajero", "Gerente", "Dueño"));

    options.AddPolicy("CanViewReports", policy =>
        policy.RequireRole("Gerente", "Dueño", "Supervisor"));

    options.AddPolicy("CanManageStock", policy =>
        policy.RequireRole("Gerente", "Dueño", "Bodeguero"));

    options.AddPolicy("CanManageConfig", policy =>
        policy.RequireRole("Gerente", "Dueño"));

    options.AddPolicy("SuperAdminOnly", policy =>
        policy.RequireRole("SuperAdmin"));

    // Políticas nuevas (control de acceso por rol en rutas)
    options.AddPolicy(Policies.CanUseAI, policy =>
        policy.RequireRole("Dueño", "Gerente"));

    options.AddPolicy(Policies.CanViewCatalogCosts, policy =>
        policy.RequireRole("Dueño", "Gerente"));

    options.AddPolicy(Policies.CanViewRecipes, policy =>
        policy.RequireRole("Dueño", "Gerente", "Bodeguero"));

    options.AddPolicy(Policies.CanViewClientes, policy =>
        policy.RequireRole("Dueño", "Gerente", "Cajero"));

    options.AddPolicy(Policies.CanViewVentas, policy =>
        policy.RequireRole("Dueño", "Gerente", "Supervisor", "Cajero"));

    options.AddPolicy(Policies.CanViewCatalog, policy =>
        policy.RequireRole("Dueño", "Gerente", "Cajero", "Bodeguero"));

    options.AddPolicy(Policies.CanViewPreciosVolumen, policy =>
        policy.RequireRole("Dueño", "Gerente", "Cajero"));

    // Notificaciones: todos los roles del tenant; el filtro por tipo y rol lo aplica el controlador
    options.AddPolicy(Policies.CanViewNotificaciones, policy =>
        policy.RequireRole("Dueño", "Gerente", "Supervisor", "Cajero", "Bodeguero"));

    // Migración de endpoints con Roles = "..." o solo TenantAccess: mismos roles efectivos que antes
    options.AddPolicy(Policies.CanManagePasswordRecovery, policy =>
        policy.RequireRole("Dueño", "Gerente"));

    options.AddPolicy(Policies.CanViewAIHealth, policy =>
        policy.RequireRole("Dueño"));

    options.AddPolicy(Policies.CanViewConfiguracion, policy =>
        policy.RequireRole("Dueño", "Gerente", "Supervisor", "Cajero", "Bodeguero"));

    options.AddPolicy(Policies.CanUpdateZonaHorariaDefecto, policy =>
        policy.RequireRole("Dueño"));

    // Solo autenticación (cualquier rol): endpoints de sesión y cambio de contraseña
    options.AddPolicy(Policies.Authenticated, policy =>
        policy.RequireAuthenticatedUser());

    // Deny-by-default: un endpoint sin política explícita exige al menos autenticación
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

// 403 de políticas con cuerpo JSON y código FORBIDDEN
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, ForbiddenJsonAuthorizationResultHandler>();

// ── CORS ─────────────────────────────────────────────────────────────────────
var posOrigin = config["Cors:PosOrigin"] ?? "https://pos.saas.com";
var adminOrigin = config["Cors:AdminOrigin"] ?? "https://admin.saas.com";

builder.Services.AddCors(opt => opt.AddPolicy("SaaS", policy =>
{
    policy.WithOrigins(posOrigin, adminOrigin)
          // Restringir las cabeceras a las que los clientes POS y Admin realmente envían
          // (ver src/SaasPOS.Web/src/lib/api.ts y src/SaasPOS.Admin/src/lib/api.ts):
          //   - Content-Type: ambos clientes serializan el body como application/json.
          //   - Authorization: ambos clientes inyectan el JWT como "Bearer <token>".
          //   - X-Timezone: ambos clientes envían la zona horaria del navegador (detectTimezone).
          // No se usa AllowAnyHeader() para evitar permitir cabeceras arbitrarias en el preflight.
          .WithHeaders("Content-Type", "Authorization", "X-Timezone")
          // Restringir los métodos a los verbos REST que exponen los controladores,
          // más OPTIONS (requerido por el preflight CORS del navegador).
          // Se reemplaza AllowAnyMethod() para no habilitar verbos no utilizados.
          .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
          .AllowCredentials();
}));

// ── Parámetros de validación JWT para Rate Limiting diferenciado ────────────────
// Se construyen aquí (fuera del lambda) para reutilizar la misma instancia en cada petición.
// Coinciden con los parámetros del middleware de Authentication.
var rateLimitTokenValidationParameters = new TokenValidationParameters
{
    ValidateIssuer = true,
    ValidateAudience = true,
    ValidateLifetime = true,
    ValidateIssuerSigningKey = true,
    ValidIssuer = issuer,
    ValidAudience = audience,
    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey)),
    ClockSkew = TimeSpan.Zero,
    RoleClaimType = "role",
    NameClaimType = "sub"
};

// ── IServiceScopeFactory singleton para auditoría de rate limiting ────────────
// Se declara aquí y se asigna tras builder.Build() para evitar el race condition
// donde Task.Run accede a RequestServices ya disposed (Bug 2 — Req 2.2).
IServiceScopeFactory? hostScopeFactory = null;

// ── Rate Limiting (Req 23.1, 23.2, 23.3) ──────────────────────────────────────
builder.Services.AddRateLimiter(options =>
{
    // Rate Limiting Diferenciado:
    // - Tráfico autenticado (JWT válido con claim "sub"): 300 req/min por IP:UserId
    // - Tráfico no autenticado (sin JWT o JWT inválido): 100 req/min por IP
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        // Extraer IP real del cliente (soporta X-Forwarded-For)
        var ip = RateLimitHelpers.ObtenerIpCliente(context);

        // Intentar extraer UserId del token JWT (validación inline)
        var userId = RateLimitHelpers.ExtraerUserIdDeToken(context, rateLimitTokenValidationParameters);

        if (userId is not null)
        {
            var partitionKey = $"{ip}:{userId}";

            // Almacenar metadata para el middleware de headers X-RateLimit-*
            context.Items["RateLimit_IsAuthenticated"] = true;
            context.Items["RateLimit_Limit"] = 300;
            context.Items["RateLimit_UserId"] = userId;

            // Calcular remaining y reset para headers X-RateLimit-*
            var (remaining, resetTimestamp) = RateLimitHeadersMiddleware.TrackRequest(partitionKey, 300);
            context.Items["RateLimit_Remaining"] = remaining;
            context.Items["RateLimit_Reset"] = resetTimestamp;

            // Partición autenticada: IP:UserId → 300 req/min (Fixed Window)
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: partitionKey,
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 300,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
        }

        // Almacenar metadata para tráfico anónimo
        context.Items["RateLimit_IsAuthenticated"] = false;
        context.Items["RateLimit_Limit"] = 100;

        // Partición anónima: IP → 100 req/min (Fixed Window)
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ip,
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });

    // LoginPolicy: 3 intentos / 30 min por IP+email
    // Particionado por IP:email para protección granular contra fuerza bruta.
    // Se aplica independientemente del estado de autenticación (JWT válido o no).
    options.AddPolicy("LoginPolicy", context =>
    {
        var ip = RateLimitHelpers.ObtenerIpCliente(context);
        var email = RateLimitHelpers.ExtraerEmailDeBody(context);
        var partitionKey = $"{ip}:{email}";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: partitionKey,
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3,
                Window = TimeSpan.FromMinutes(30),
                QueueLimit = 0
            });
    });

    // Req 23.3: Password Recovery — 3 solicitudes/hora por IP (particionado por IP)
    options.AddPolicy("PasswordRecoveryPolicy", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0
            }));

    // Req 9.1–9.5: AIRateLimit — Fixed Window por ComercioId, configurable desde NvidiaAISettings
    var aiSettings = config.GetSection(NvidiaAISettings.SectionName).Get<NvidiaAISettings>() ?? new NvidiaAISettings();
    options.AddPolicy("AIRateLimit", context =>
    {
        // Extraer ComercioId del token JWT para particionar por tenant
        var comercioId = ExtraerComercioIdDeToken(context, rateLimitTokenValidationParameters);
        var partitionKey = comercioId ?? "anonymous";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: partitionKey,
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = aiSettings.RequestsPerMinutePerTenant,
                Window = TimeSpan.FromSeconds(60),
                QueueLimit = 0
            });
    });

    // Req 7.8: ChatBIRateLimit — 20 consultas/hora por usuario para el endpoint de Chat BI
    options.AddPolicy("ChatBIRateLimit", context =>
    {
        // Particionar por UserId extraído del token JWT
        var userId = RateLimitHelpers.ExtraerUserIdDeToken(context, rateLimitTokenValidationParameters);
        var partitionKey = userId ?? "anonymous";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"chatbi:{partitionKey}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0
            });
    });

    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // NOTA: OnRejected se configura con una referencia temporal; el scopeFactory real
    // se asigna después de builder.Build() mediante la variable capturada por closure.
    // Se usa un placeholder que se sobreescribe más abajo, tras construir el app.
    options.OnRejected = async (context, cancellationToken) =>
    {
        // Calcular Retry-After desde metadata del lease, con clamp entre 1 y 1800
        var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? (int)Math.Ceiling(retryAfter.TotalSeconds)
            : 60;
        retryAfterSeconds = Math.Clamp(retryAfterSeconds, 1, 1800);

        // Establecer headers de respuesta
        context.HttpContext.Response.Headers["Retry-After"] = retryAfterSeconds.ToString();
        context.HttpContext.Response.ContentType = "application/json";
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        // Determinar si el path es de AI para mensaje específico
        var isAI = context.HttpContext.Request.Path.Value?.Contains("/ai/", StringComparison.OrdinalIgnoreCase) == true;

        // Determinar si el path es login para incluir campo adicional retryAfterSeconds
        var isLogin = context.HttpContext.Request.Path.Value?.Contains("/auth/login", StringComparison.OrdinalIgnoreCase) == true;

        // Body JSON con campos error y code (en español)
        var responseBody = new Dictionary<string, object>
        {
            ["error"] = isAI
                ? "Límite de solicitudes de IA excedido para este tenant. Intente de nuevo más tarde."
                : "Demasiadas solicitudes. Intente de nuevo más tarde.",
            ["code"] = isAI ? "AI_RATE_LIMIT_EXCEEDED" : "RATE_LIMIT_EXCEEDED"
        };

        // Si es login, incluir campo adicional retryAfterSeconds
        if (isLogin)
            responseBody["retryAfterSeconds"] = retryAfterSeconds;

        // Si es AI, incluir retryAfterSeconds para el cliente
        if (isAI)
            responseBody["retryAfterSeconds"] = retryAfterSeconds;

        await context.HttpContext.Response.WriteAsJsonAsync(responseBody, cancellationToken);

        // Auditoría fire-and-forget (no bloquear la respuesta).
        // Se extrae toda la información del HttpContext de forma SINCRÓNICA aquí,
        // antes de que el scope del request pueda ser disposed.
        // El scopeFactory singleton se captura del host root (asignado post-Build más abajo).
        var auditIp = RateLimitHelpers.ObtenerIpCliente(context.HttpContext);
        var auditPath = context.HttpContext.Request.Path.ToString();
        int? auditUserId = null;
        if (context.HttpContext.Items.TryGetValue("RateLimit_UserId", out var auditUserIdObj)
            && auditUserIdObj is string auditUserIdStr
            && int.TryParse(auditUserIdStr, out var parsedAuditUserId))
        {
            auditUserId = parsedAuditUserId;
        }
        _ = RegistrarAuditoriaRechazoAsync(hostScopeFactory!, auditIp, auditPath, auditUserId);
    };
});

// ── Deserialización JSON segura (Req 3.3) ─────────────────────────────────────
// Opciones restrictivas que prohíben la inferencia de tipos polimórficos no declarados.
// System.Text.Json por defecto NO soporta polimorfismo salvo que se configure explícitamente,
// pero se deshabilita explícitamente para defensa en profundidad.
builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
{
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    // Prohibir lecturas/escrituras polimórficas no declaradas
    options.SerializerOptions.TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
    // No permitir trailing commas ni comments (payloads estrictos)
    options.SerializerOptions.ReadCommentHandling = JsonCommentHandling.Disallow;
    options.SerializerOptions.AllowTrailingCommas = false;
    // Profundidad máxima de deserialización para prevenir ataques de recursión
    options.SerializerOptions.MaxDepth = 32;
});

// ── Cookie Policy segura (Req 3.6) ───────────────────────────────────────────
// Configura todas las cookies de sesión con HttpOnly, Secure, SameSite=Strict
// y expiración alineada con el tiempo de vida del JWT.
var jwtExpirationMinutes = config.GetValue("JwtSettings:ExpirationMinutes", 60);
builder.Services.Configure<CookiePolicyOptions>(options =>
{
    options.HttpOnly = Microsoft.AspNetCore.CookiePolicy.HttpOnlyPolicy.Always;
    options.Secure = CookieSecurePolicy.Always;
    options.MinimumSameSitePolicy = SameSiteMode.Strict;
});
// Spec sesion-inactividad-y-expiracion-por-rol (Tarea 5.1, Req 1.2):
// Desacople del MaxAge de la cookie antiforgery respecto de la vida del access
// token. Antes se ataba a JwtSettings:ExpirationMinutes (p. ej. 60 min), lo que
// hacia caducar la proteccion CSRF en minutos. Con la sliding expiration por rol,
// la vida del token es corta y se renueva en silencio, de modo que atar el
// antiforgery a ese valor romperia el POST protegido tras una renovacion. Por eso
// el MaxAge se ata ahora al TOPE ABSOLUTO MAXIMO de la sesion (el mayor entre
// AbsoluteMaxMinutesByRole y AbsoluteMaxMinutesDefault): la cookie CSRF vive, como
// mucho, lo que puede vivir la sesion mas larga posible, nunca menos.
var absoluteMaxDefault = config.GetValue("JwtSettings:AbsoluteMaxMinutesDefault", 720);
var antiforgeryMaxAgeMinutes = config
    .GetSection("JwtSettings:AbsoluteMaxMinutesByRole")
    .GetChildren()
    .Select(c => c.Get<int>())
    .Append(absoluteMaxDefault)
    .Max();
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    // MaxAge atado al tope absoluto maximo de sesion, no a la vida del access token.
    options.Cookie.MaxAge = TimeSpan.FromMinutes(antiforgeryMaxAgeMinutes);
});

// ── Controllers + Swagger ─────────────────────────────────────────────────────
builder.Services.AddControllers(options =>
{
    options.Filters.Add<SaasPOS.Api.Filters.TimezoneResponseFilter>();
})
.AddJsonOptions(options =>
{
    // Req 3.3: Opciones restrictivas de System.Text.Json para controllers
    options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
    options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    // Prohibir inferencia de tipos polimórficos no declarados
    options.JsonSerializerOptions.TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
    // No permitir trailing commas ni comments — solo JSON estricto
    options.JsonSerializerOptions.ReadCommentHandling = JsonCommentHandling.Disallow;
    options.JsonSerializerOptions.AllowTrailingCommas = false;
    // Profundidad máxima para prevenir ataques de recursión profunda
    options.JsonSerializerOptions.MaxDepth = 32;
    // Conversión de enums como strings para legibilidad
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "SaasPOS API",
        Version = "v1",
        Description = "Multi-tenant SaaS POS system API"
    });

    // Agregar soporte de JWT bearer en la UI de Swagger
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        In = ParameterLocation.Header,
        Description = "Enter: Bearer {token}",
        Name = "Authorization",
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

// ── Kestrel Body Size Limit (Req 23.12: 1MB default) ──────────────────────────
// NOTA: Para el endpoint de carga de la firma electrónica del SRI, usar [RequestSizeLimit(5_242_880)]
// en la acción del controlador para permitir hasta 5MB.
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 1_048_576; // 1 MB
});

// ── Build ─────────────────────────────────────────────────────────────────────
var app = builder.Build();

// Capturar IServiceScopeFactory del container root (singleton, vive toda la vida del host).
// Esto resuelve el Bug 2: evita acceder a RequestServices dentro de Task.Run
// cuando el scope del request ya puede haber sido disposed (Req 2.2).
hostScopeFactory = app.Services.GetRequiredService<IServiceScopeFactory>();

// ── Validación de configuración de NVIDIA AI al inicio (Req 1.7, 3.2) ─────────
{
    var logger = app.Services.GetRequiredService<ILogger<Program>>();
    var nvAiSettings = config.GetSection(NvidiaAISettings.SectionName).Get<NvidiaAISettings>() ?? new NvidiaAISettings();

    // Advertir si la API key está vacía
    if (string.IsNullOrWhiteSpace(nvAiSettings.ApiKey))
    {
        logger.LogWarning("NvidiaAI: ApiKey no está configurada. El servicio de IA no estará disponible.");
    }

    // Validar rangos numéricos y aplicar defaults con log de error
    if (nvAiSettings.TimeoutSeconds < 5 || nvAiSettings.TimeoutSeconds > 120)
    {
        logger.LogError(
            "NvidiaAI: TimeoutSeconds = {Value} fuera del rango válido [5, 120]. Se usará el valor por defecto: 30.",
            nvAiSettings.TimeoutSeconds);
    }

    if (nvAiSettings.Temperature < 0.0 || nvAiSettings.Temperature > 2.0)
    {
        logger.LogError(
            "NvidiaAI: Temperature = {Value} fuera del rango válido [0.0, 2.0]. Se usará el valor por defecto: 1.0.",
            nvAiSettings.Temperature);
    }

    if (nvAiSettings.TopP < 0.0 || nvAiSettings.TopP > 1.0)
    {
        logger.LogError(
            "NvidiaAI: TopP = {Value} fuera del rango válido [0.0, 1.0]. Se usará el valor por defecto: 0.95.",
            nvAiSettings.TopP);
    }

    if (nvAiSettings.MaxTokens < 1 || nvAiSettings.MaxTokens > 131072)
    {
        logger.LogError(
            "NvidiaAI: MaxTokens = {Value} fuera del rango válido [1, 131072]. Se usará el valor por defecto: 16384.",
            nvAiSettings.MaxTokens);
    }
}

// ── Middleware pipeline (order matters) ───────────────────────────────────────
// Req 18.2/18.3: el manejador global de excepciones debe ir primero para capturar todos los errores
app.UseMiddleware<GlobalExceptionMiddleware>();

// Req 23.4/23.5: cabeceras de seguridad en cada respuesta
app.UseMiddleware<SecurityHeadersMiddleware>();

// Req 23.7/23.9/23.11/23.12: validación de entrada (inyección SQL, XSS, Content-Type)
app.UseMiddleware<InputValidationMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

// Req 3.6: Aplicar política de cookies seguras (HttpOnly, Secure, SameSite=Strict)
app.UseCookiePolicy();

app.UseCors("SaaS");

// Req 23.6: middleware de bloqueo por IP (protección contra DDoS) — debe ir antes del rate limiter
// ============================================================================
// MODIFICACIÓN TEMPORAL SOLO PARA PRUEBAS E2E (Playwright) - RESTAURAR AL TERMINAR
//
// Motivo: la suite E2E genera cientos de peticiones desde una sola IP (127.0.0.1) en
// pocos minutos, lo que dispara el bloqueo por IP (500 req / 5 min -> 403 IP_BLOCKED)
// y el rate limiter, y contamina los resultados con falsos fallos de login.
// Para evitar ese conflicto durante las pruebas, ambos controles se pueden omitir
// con variables de entorno al arrancar la API (solo en Development):
//   Security__DisableIpBlocking=true
//   Security__DisableRateLimiter=true
//
// Por defecto ambos valen false, por lo que el comportamiento normal NO cambia.
// El bloqueo de cuenta (AccountLockoutService) y el límite de 3 intentos del
// AuthController NO se ven afectados por este interruptor.
//
// RESTAURAR cuando terminen las pruebas: reiniciar la API SIN esas variables de
// entorno. Si se quiere retirar el interruptor por completo, dejar solo:
//   app.UseMiddleware<IpBlockingMiddleware>();
//   app.UseRateLimiter();
// Ver la sección "Interruptor temporal de rate limit para E2E" del README.md.
// ============================================================================
var omitirIpBlocking = app.Environment.IsDevelopment()
    && app.Configuration.GetValue<bool>("Security:DisableIpBlocking");
var omitirRateLimiter = app.Environment.IsDevelopment()
    && app.Configuration.GetValue<bool>("Security:DisableRateLimiter");

if (omitirIpBlocking || omitirRateLimiter)
{
    // Aviso visible en consola para que nadie olvide que la protección está apagada.
    app.Logger.LogWarning(
        "ATENCIÓN: protecciones omitidas para pruebas E2E (IpBlocking={IpBlocking}, RateLimiter={RateLimiter}). Reiniciar la API sin las variables Security__Disable* al terminar.",
        omitirIpBlocking, omitirRateLimiter);
}

if (!omitirIpBlocking)
{
    app.UseMiddleware<IpBlockingMiddleware>();
}

if (!omitirRateLimiter)
{
    app.UseRateLimiter();
}

app.UseAuthentication();

// Headers X-RateLimit-* para tráfico autenticado (Req 2.5)
// Debe ir después de Authentication para que el fallback pueda leer context.User
app.UseMiddleware<RateLimitHeadersMiddleware>();
app.UseMiddleware<JtiValidationMiddleware>();
app.UseMiddleware<RouteAuthorizationMiddleware>();
app.UseMiddleware<TenantContextMiddleware>();
app.UseMiddleware<CrossTenantGuardMiddleware>();
app.UseMiddleware<TimezoneResolutionMiddleware>();
app.UseAuthorization();

app.MapControllers();

// ── Creación automática del esquema (solo Development) ────────────────────────
// Las migraciones EF Core son la fuente de verdad del esquema (ver README-migrations.md).
// En Development se usa EnsureCreated() por conveniencia; en producción el esquema se
// aplica con el script idempotente revisado por el DBA. NO usar EnsureCreated() en producción.
if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
}

app.Run();

// ─────────────────────────────────────────────────────────────────────────────
// Función auxiliar para extraer ComercioId del token JWT (para rate limiting de AI).
// Valida el token y extrae el claim "comercioId". Retorna null si no se puede extraer.
// ─────────────────────────────────────────────────────────────────────────────
static string? ExtraerComercioIdDeToken(HttpContext context, TokenValidationParameters parameters)
{
    var authHeader = context.Request.Headers["Authorization"].FirstOrDefault();
    if (string.IsNullOrEmpty(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        return null;

    var token = authHeader["Bearer ".Length..].Trim();
    if (string.IsNullOrEmpty(token))
        return null;

    try
    {
        var handler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler();
        var principal = handler.ValidateToken(token, parameters, out _);

        // Extraer el claim "comercioId" que identifica al tenant
        var comercioIdClaim = principal.FindFirst("comercioId");
        return comercioIdClaim?.Value;
    }
    catch
    {
        // Token inválido → no se puede extraer ComercioId
        return null;
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Función auxiliar para auditoría de rechazos por rate limiting (fire-and-forget).
// Registra en la tabla LogsAuditoria con accion="RateLimitExcedido".
// Se ejecuta asíncronamente sin bloquear la respuesta 429 (Req 8.1–8.5).
//
// Fix Bug 2 (Req 2.2): recibe IServiceScopeFactory del host root (singleton) y los
// datos del request ya extraídos SINCRÓNICAMENTE por el llamador, evitando acceder a
// HttpContext/RequestServices dentro de Task.Run cuando el scope ya puede estar disposed.
// ─────────────────────────────────────────────────────────────────────────────
static Task RegistrarAuditoriaRechazoAsync(
    IServiceScopeFactory scopeFactory,
    string ipAddress,
    string path,
    int? usuarioId)
{
    return Task.Run(async () =>
    {
        try
        {
            // Usar scopeFactory singleton capturado del host root — nunca se dispone
            // mientras el proceso esté activo, a diferencia de RequestServices.
            using var scope = scopeFactory.CreateScope();
            var auditService = scope.ServiceProvider.GetRequiredService<IAuditService>();

            // Determinar qué política causó el rechazo en base al path ya capturado
            var policy = path.Contains("/auth/login", StringComparison.OrdinalIgnoreCase) ? "Login"
                : path.Contains("/password-recovery", StringComparison.OrdinalIgnoreCase) ? "PasswordRecovery"
                : usuarioId.HasValue ? "Authenticated"
                : "Global";

            await auditService.RegistrarAsync(
                comercioId: 0,
                usuarioId: usuarioId,
                accion: "RateLimitExcedido",
                tablaAfectada: "Seguridad",
                registroId: "0",
                valoresAnteriores: null,
                valoresNuevos: new { IpAddress = ipAddress, Path = path, Policy = policy });
        }
        catch
        {
            // Descartar error silenciosamente — la auditoría nunca debe afectar la respuesta 429
        }
    });
}

// Exponer Program para las pruebas de integración
public partial class Program { }
