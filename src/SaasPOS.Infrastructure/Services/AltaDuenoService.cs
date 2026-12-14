using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using SaasPOS.Application.DTOs;
using SaasPOS.Application.DTOs.Results;
using SaasPOS.Application.Helpers;
using SaasPOS.Application.Interfaces;
using SaasPOS.Domain.Entities;
using SaasPOS.Infrastructure.Data;

namespace SaasPOS.Infrastructure.Services;

/// <summary>
/// Alta del Dueño de un comercio realizada por el SuperAdmin. No aplica SubscriptionGuard ni
/// límites del plan. La contraseña temporal se registra como una solicitud de recuperación
/// Aprobada (cifrada, 24h) para poder reconsultarla con el flujo existente.
/// </summary>
public class AltaDuenoService : IAltaDuenoService
{
    // Vigencia de la contraseña temporal, igual que la recuperación de contraseña.
    private const int ExpiracionHoras = 24;

    // Código SQLSTATE de PostgreSQL para violación de unicidad.
    private const string ViolacionUnicidad = "23505";

    private readonly AppDbContext _dbContext;
    private readonly IPasswordEncryptionService _passwordEncryption;
    private readonly IAuditService _auditService;
    private readonly ILogger<AltaDuenoService> _logger;

    public AltaDuenoService(
        AppDbContext dbContext,
        IPasswordEncryptionService passwordEncryption,
        IAuditService auditService,
        ILogger<AltaDuenoService> logger)
    {
        _dbContext = dbContext;
        _passwordEncryption = passwordEncryption;
        _auditService = auditService;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<AltaDuenoResult> CrearDuenoAsync(int comercioId, string nombre, string email, int superAdminId)
    {
        // Validación y normalización (recorte de espacios) de la entrada.
        var validacion = AltaDuenoValidator.Validate(nombre, email);
        if (!validacion.IsValid)
            return AltaDuenoResult.Fail(AltaDuenoErrorCode.DatosInvalidos, validacion.Error!);

        var nombreLimpio = validacion.Nombre;
        var emailLimpio = validacion.Email;

        // El comercio debe existir (se ignoran los filtros de tenant: el SuperAdmin es cross-tenant).
        var comercioExiste = await _dbContext.Comercios
            .IgnoreQueryFilters()
            .AnyAsync(c => c.Id == comercioId);
        if (!comercioExiste)
            return AltaDuenoResult.Fail(AltaDuenoErrorCode.ComercioNoEncontrado, "El comercio no existe.");

        // Solo puede existir un Dueño activo por comercio.
        var tieneDueno = await _dbContext.Usuarios
            .IgnoreQueryFilters()
            .AnyAsync(u => u.ComercioId == comercioId && u.Rol == "Dueño" && u.Activo);
        if (tieneDueno)
            return AltaDuenoResult.Fail(AltaDuenoErrorCode.DuenoYaExiste, "El comercio ya tiene un Dueño activo.");

        // El correo es único globalmente; comparación exacta, igual que el login.
        var emailExiste = await _dbContext.Usuarios
            .IgnoreQueryFilters()
            .AnyAsync(u => u.Email == emailLimpio);
        if (emailExiste)
            return AltaDuenoResult.Fail(AltaDuenoErrorCode.EmailDuplicado, "Ya existe un usuario con ese correo.");

        await using var transaccion = await _dbContext.Database.BeginTransactionAsync();
        try
        {
            var temporal = PasswordPolicy.GenerateCompliantTemporary(12);

            var dueno = new Usuario
            {
                ComercioId = comercioId,
                SucursalId = null,
                Nombre = nombreLimpio,
                Email = emailLimpio,
                Rol = "Dueño",
                Activo = true,
                DebeCambiarPassword = true,
                PasswordHash = AuthService.HashPassword(temporal),
            };
            _dbContext.Usuarios.Add(dueno);
            await _dbContext.SaveChangesAsync();

            var ahora = DateTime.UtcNow;
            var fechaExpiracion = ahora.AddHours(ExpiracionHoras);
            var solicitud = new SolicitudRecuperacion
            {
                UsuarioId = dueno.Id,
                ComercioId = comercioId,
                Estado = "Aprobada",
                AprobadoPor = superAdminId,
                FechaSolicitud = ahora,
                FechaResolucion = ahora,
                FechaExpiracion = fechaExpiracion,
                PasswordTemporalCifrada = _passwordEncryption.Encrypt(temporal),
            };
            _dbContext.SolicitudesRecuperacion.Add(solicitud);
            await _dbContext.SaveChangesAsync();

            // Auditoría sin secretos (ni hash ni contraseña temporal).
            await _auditService.RegistrarAsync(
                comercioId: comercioId,
                usuarioId: superAdminId,
                accion: "Crear",
                tablaAfectada: "Usuarios",
                registroId: dueno.Id.ToString(),
                valoresAnteriores: null,
                valoresNuevos: new
                {
                    dueno.Id,
                    dueno.Nombre,
                    dueno.Email,
                    dueno.Rol,
                    dueno.SucursalId,
                    dueno.Activo,
                });

            await transaccion.CommitAsync();

            var dto = new UsuarioComercioDto(dueno.Id, dueno.Nombre, dueno.Email, dueno.Rol, dueno.Activo);
            return AltaDuenoResult.Ok(new CrearDuenoResponse(dto, solicitud.Id, temporal, fechaExpiracion));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == ViolacionUnicidad)
        {
            // Carrera entre la comprobación previa y la inserción: se revierte y se mapea por restricción.
            await transaccion.RollbackAsync();
            _logger.LogWarning("Violación de unicidad en el alta del Dueño (restricción {Constraint}).", ((PostgresException)ex.InnerException).ConstraintName);

            return ((PostgresException)ex.InnerException).ConstraintName switch
            {
                "ix_usuarios_email" => AltaDuenoResult.Fail(AltaDuenoErrorCode.EmailDuplicado, "Ya existe un usuario con ese correo."),
                "ux_usuarios_dueno_activo" => AltaDuenoResult.Fail(AltaDuenoErrorCode.DuenoYaExiste, "El comercio ya tiene un Dueño activo."),
                _ => throw new InvalidOperationException("Violación de unicidad no esperada en el alta del Dueño.", ex),
            };
        }
    }
}
