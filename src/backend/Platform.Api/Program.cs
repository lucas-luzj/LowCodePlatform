using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Endpoints;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Application.DependencyInjection;
using LowCodePlatform.Authorization.Infrastructure.DependencyInjection;
using LowCodePlatform.BusinessData.Application.DependencyInjection;
using LowCodePlatform.BusinessData.Infrastructure.DependencyInjection;
using LowCodePlatform.Definition.Application.Import;
using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Domain.FieldTypes;
using LowCodePlatform.Definition.Infrastructure;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Query.Application.DependencyInjection;
using LowCodePlatform.Query.Infrastructure.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddSingleton<PostgresConnectionFactory>();
builder.Services.AddDefinitionSchemaValidator();
builder.Services.AddDefinitionSemanticValidators();
builder.Services.AddDefinitionInfrastructure();
builder.Services.AddSingleton(DefaultFieldTypeRegistry.Create());
builder.Services.AddScoped<DefinitionValidationCoordinator>();
builder.Services.AddScoped<DefinitionPackageImporter>();
builder.Services.AddBusinessDataApplication();
builder.Services.AddBusinessDataInfrastructure();
builder.Services.AddAuthorizationApplication();
builder.Services.AddAuthorizationInfrastructure();
builder.Services.AddQueryApplication();
builder.Services.AddQueryInfrastructure();

builder.Services
    .AddAuthentication(AdminAuthenticationDefaults.Scheme)
    .AddScheme<AdminAuthenticationOptions, AdminAuthenticationHandler>(
        AdminAuthenticationDefaults.Scheme,
        _ => { });
builder.Services.AddAuthorization();

var app = builder.Build();

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi();

app.MapGet("/health", () => Results.Ok(new
{
    status = "healthy",
    service = "lowcode-platform-api",
    api_version = "v1",
    contract_version = "1.0.0",
    timestamp = DateTimeOffset.UtcNow
}))
.WithName("HealthCheck");

app.MapApplicationEndpoints();
app.MapDefinitionEndpoints();
app.MapPackageImportEndpoints();
app.MapRuntimeRecordEndpoints();
app.MapRuntimeRelationEndpoints();
app.MapQueryEndpoints();

app.Run();

public partial class Program;
