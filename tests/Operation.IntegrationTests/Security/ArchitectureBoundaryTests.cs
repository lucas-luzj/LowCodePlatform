using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Infrastructure.Persistence;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Security;

public sealed class ArchitectureBoundaryTests
{
    [Fact]
    public void B1_11_OperationApplication_DoesNotReferenceNpgsqlOrBusinessDataInfrastructure()
    {
        var references = typeof(OperationRuntime).Assembly
            .GetReferencedAssemblies()
            .Select(static assembly => assembly.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain("Npgsql", references, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(references, name => name.Contains("BusinessData.Infrastructure", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(references, name => name.Contains("Authorization.Infrastructure", StringComparison.OrdinalIgnoreCase));

        var csproj = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "backend",
            "Modules",
            "Operation",
            "Operation.Application",
            "Operation.Application.csproj"));
        Assert.DoesNotContain("Npgsql", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BusinessData.Infrastructure", csproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void B1_11_OperationInfrastructure_DoesNotReferenceBusinessDataInfrastructure()
    {
        var references = typeof(PostgresOperationTransactionRunner).Assembly
            .GetReferencedAssemblies()
            .Select(static assembly => assembly.Name ?? string.Empty)
            .ToArray();

        Assert.Contains("Npgsql", references, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(references, name => name.Contains("BusinessData.Infrastructure", StringComparison.OrdinalIgnoreCase));

        var csproj = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "backend",
            "Modules",
            "Operation",
            "Operation.Infrastructure",
            "Operation.Infrastructure.csproj"));
        Assert.DoesNotContain("BusinessData.Infrastructure", csproj, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root containing 'global.json' was not found.");
    }
}
