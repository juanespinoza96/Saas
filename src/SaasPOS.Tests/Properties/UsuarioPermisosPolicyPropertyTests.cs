using FsCheck;
using FsCheck.Xunit;
using SaasPOS.Api.Security;

namespace SaasPOS.Tests.Properties;

/// <summary>
/// Pruebas de la Property 5 (reglas actor/objetivo sobre usuarios) sobre
/// <see cref="UsuarioPermisosPolicy.Evaluar"/>.
/// **Validates: Requirements 9.1, 9.2, 9.3, 9.4, 9.5, 9.6, 9.7, 9.8, 9.9, 9.10, 9.11**
/// </summary>
public class UsuarioPermisosPolicyPropertyTests
{
    private static readonly string[] Roles = { "Dueño", "Gerente", "Supervisor", "Cajero", "Bodeguero", "SuperAdmin" };
    private static readonly string?[] RolesNuevos = { null, "Dueño", "Gerente", "Supervisor", "Cajero", "Bodeguero" };
    private static readonly AccionUsuario[] Acciones =
        { AccionUsuario.Crear, AccionUsuario.Desactivar, AccionUsuario.Activar, AccionUsuario.Editar, AccionUsuario.CambiarRol };

    /// <summary>
    /// Oráculo independiente: tabla ordenada de reglas (condición, código) tomada de los requisitos 9.x.
    /// Devuelve null cuando la acción está permitida.
    /// </summary>
    private static string? CodigoEsperado(
        AccionUsuario accion, string rolActor, int idActor,
        string rolObjetivo, int idObjetivo, string? rolNuevo, bool unicoDueno)
    {
        var esDueno = rolActor == "Dueño";
        var esGerente = rolActor == "Gerente";
        var hayObjetivo = accion != AccionUsuario.Crear;
        var objDueno = hayObjetivo && rolObjetivo == "Dueño";
        var objGerente = hayObjetivo && rolObjetivo == "Gerente";
        var mismo = hayObjetivo && idActor == idObjetivo;

        var reglas = new List<(bool Aplica, string Codigo)>
        {
            (!esDueno && !esGerente, "ACCION_NO_PERMITIDA"),
            (accion == AccionUsuario.Desactivar && mismo, "AUTODESACTIVACION_NO_PERMITIDA"),
            (accion == AccionUsuario.Desactivar && objDueno && unicoDueno, "CANNOT_REMOVE_OWNER"),
            (accion == AccionUsuario.CambiarRol && objDueno, "CANNOT_CHANGE_OWNER_ROLE"),
            ((accion == AccionUsuario.Crear || accion == AccionUsuario.CambiarRol) && rolNuevo == "Dueño",
                "ASIGNAR_DUENO_NO_PERMITIDO"),
            (esGerente && objDueno, "GERENTE_NO_GESTIONA_DUENO"),
            (esGerente && objGerente && !mismo
                && (accion == AccionUsuario.Editar || accion == AccionUsuario.CambiarRol), "GERENTE_NO_EDITA_GERENTE"),
            (esGerente && accion == AccionUsuario.CambiarRol && mismo, "AUTOCAMBIO_ROL_NO_PERMITIDO"),
        };

        foreach (var (aplica, codigo) in reglas)
            if (aplica) return codigo;
        return null;
    }

    /// <summary>Property 5: la decisión coincide con el oráculo en todas las combinaciones.</summary>
    [Property(MaxTest = 500)]
    public bool Evaluar_CoincideConLaTablaDeReglas(
        byte actor, byte objetivo, byte accion, byte rolNuevo, byte idA, byte idO, bool unicoDueno)
    {
        var a = Acciones[accion % Acciones.Length];
        var rolActor = Roles[actor % Roles.Length];
        var idActor = 1 + idA % 3;
        // En Crear no hay objetivo: rol vacío e id 0 (contrato de la política)
        var rolObj = a == AccionUsuario.Crear ? string.Empty : Roles[objetivo % Roles.Length];
        var idObj = a == AccionUsuario.Crear ? 0 : 1 + idO % 3;
        var rolNuevoSel = RolesNuevos[rolNuevo % RolesNuevos.Length];

        var decision = UsuarioPermisosPolicy.Evaluar(a, rolActor, idActor, rolObj, idObj, rolNuevoSel, unicoDueno);
        var esperado = CodigoEsperado(a, rolActor, idActor, rolObj, idObj, rolNuevoSel, unicoDueno);

        var coherente = decision.Permitido
            ? decision.Codigo is null && decision.Mensaje is null
            : !string.IsNullOrEmpty(decision.Mensaje);
        return coherente && decision.Codigo == esperado;
    }

    /// <summary>Invariantes: nadie asigna Dueño, un Gerente nunca actúa sobre un Dueño, nadie se desactiva.</summary>
    [Property(MaxTest = 500)]
    public bool Evaluar_Invariantes(
        byte actor, byte objetivo, byte accion, byte rolNuevo, byte idA, byte idO, bool unicoDueno)
    {
        var a = Acciones[accion % Acciones.Length];
        var rolActor = Roles[actor % Roles.Length];
        var idActor = 1 + idA % 3;
        var rolObj = a == AccionUsuario.Crear ? string.Empty : Roles[objetivo % Roles.Length];
        var idObj = a == AccionUsuario.Crear ? 0 : 1 + idO % 3;
        var rn = RolesNuevos[rolNuevo % RolesNuevos.Length];

        var d = UsuarioPermisosPolicy.Evaluar(a, rolActor, idActor, rolObj, idObj, rn, unicoDueno);
        if (!d.Permitido) return true;

        var asignaDueno = (a == AccionUsuario.Crear || a == AccionUsuario.CambiarRol) && rn == "Dueño";
        var gerenteSobreDueno = rolActor == "Gerente" && rolObj == "Dueño";
        var autoDesactiva = a == AccionUsuario.Desactivar && idActor == idObj;
        var actorSinPermiso = rolActor != "Dueño" && rolActor != "Gerente";
        return !asignaDueno && !gerenteSobreDueno && !autoDesactiva && !actorSinPermiso;
    }

    // ----- Ejemplos fijos -----

    private static DecisionUsuario Eval(AccionUsuario acc, string rolActor, int idActor,
        string rolObj, int idObj, string? rolNuevo = null, bool unico = false) =>
        UsuarioPermisosPolicy.Evaluar(acc, rolActor, idActor, rolObj, idObj, rolNuevo, unico);

    [Fact]
    public void Dueno_DesactivandoseASiMismo_SeDeniega()
    {
        var d = Eval(AccionUsuario.Desactivar, "Dueño", 1, "Dueño", 1, unico: true);
        Assert.False(d.Permitido);
        Assert.Equal("AUTODESACTIVACION_NO_PERMITIDA", d.Codigo);
    }

    [Fact]
    public void Gerente_DesactivandoDueno_SeDeniega()
    {
        var d = Eval(AccionUsuario.Desactivar, "Gerente", 2, "Dueño", 1);
        Assert.False(d.Permitido);
        Assert.Equal("GERENTE_NO_GESTIONA_DUENO", d.Codigo);
    }

    [Fact]
    public void Gerente_EditandoAOtroGerente_SeDeniega()
    {
        var d = Eval(AccionUsuario.Editar, "Gerente", 2, "Gerente", 3);
        Assert.False(d.Permitido);
        Assert.Equal("GERENTE_NO_EDITA_GERENTE", d.Codigo);
    }

    [Fact]
    public void Gerente_EditandoseSinCambiarRol_SePermite()
    {
        var d = Eval(AccionUsuario.Editar, "Gerente", 2, "Gerente", 2);
        Assert.True(d.Permitido);
        Assert.Null(d.Codigo);
    }

    [Fact]
    public void Dueno_CambiandoSuPropioRol_SeDeniega()
    {
        var d = Eval(AccionUsuario.CambiarRol, "Dueño", 1, "Dueño", 1, "Gerente", unico: true);
        Assert.False(d.Permitido);
        Assert.Equal("CANNOT_CHANGE_OWNER_ROLE", d.Codigo);
    }

    [Theory]
    [InlineData("Dueño")]
    [InlineData("Gerente")]
    public void CualquierActor_AsignandoRolDueno_EnCrear_SeDeniega(string rolActor)
    {
        var d = Eval(AccionUsuario.Crear, rolActor, 1, string.Empty, 0, "Dueño");
        Assert.False(d.Permitido);
        Assert.Equal("ASIGNAR_DUENO_NO_PERMITIDO", d.Codigo);
    }

    [Theory]
    [InlineData("Dueño")]
    [InlineData("Gerente")]
    public void CualquierActor_AsignandoRolDueno_EnCambiarRol_SeDeniega(string rolActor)
    {
        var d = Eval(AccionUsuario.CambiarRol, rolActor, 1, "Cajero", 5, "Dueño");
        Assert.False(d.Permitido);
        Assert.Equal("ASIGNAR_DUENO_NO_PERMITIDO", d.Codigo);
    }
}
