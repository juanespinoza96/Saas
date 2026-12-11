namespace SaasPOS.Tests.Integration;

/// <summary>
/// Variante de Theory que omite la prueba si Docker no está disponible
/// (las pruebas de integración con Testcontainers requieren el daemon de Docker).
/// </summary>
public sealed class DockerAvailableTheoryAttribute : TheoryAttribute
{
    public DockerAvailableTheoryAttribute()
    {
        if (!DockerAvailableFactAttribute.IsDockerAvailable())
        {
            Skip = "Docker is not available. Testcontainers integration tests require Docker.";
        }
    }
}
