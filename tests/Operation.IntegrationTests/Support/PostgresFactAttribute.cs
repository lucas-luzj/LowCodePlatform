using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Support;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PostgresFactAttribute : FactAttribute
{
    public const string EnvironmentVariableName = "PG_TEST_CONNECTION_STRING";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariableName)))
        {
            Skip = "PG_TEST_CONNECTION_STRING is not set; skipping PostgreSQL integration test. " +
                   "Set it to a local PostgreSQL 18 connection string (e.g. Host=localhost;Port=5432;Username=...;Database=postgres) to run this test.";
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariableName)))
        {
            Skip = "PG_TEST_CONNECTION_STRING is not set; skipping PostgreSQL integration test. " +
                   "Set it to a local PostgreSQL 18 connection string (e.g. Host=localhost;Port=5432;Username=...;Database=postgres) to run this test.";
        }
    }
}
