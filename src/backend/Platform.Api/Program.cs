using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Services;
using LowCodePlatform.Api.Endpoints;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Api.Workers;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.BusinessModule.Application.Services;
using LowCodePlatform.BusinessModule.Application.Schema;
using LowCodePlatform.BusinessModule.Infrastructure.Persistence;
using LowCodePlatform.Authorization.Application.DependencyInjection;
using LowCodePlatform.Authorization.Infrastructure.DependencyInjection;
using LowCodePlatform.BusinessData.Application.DependencyInjection;
using LowCodePlatform.BusinessData.Infrastructure.DependencyInjection;
using LowCodePlatform.Definition.Application.Import;
using LowCodePlatform.Definition.Application.Computation;
using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Domain.FieldTypes;
using LowCodePlatform.Definition.Infrastructure;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Infrastructure.Ui;
using LowCodePlatform.Operation.Application.DependencyInjection;
using LowCodePlatform.Operation.Infrastructure.DependencyInjection;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Compilation;
using LowCodePlatform.Query.Application.DependencyInjection;
using LowCodePlatform.Query.Application.Services;
using LowCodePlatform.Query.Infrastructure.DependencyInjection;
using LowCodePlatform.Workflow.Application.DependencyInjection;
using LowCodePlatform.Workflow.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.MaxDepth = 256);
builder.Services.AddSingleton<PostgresConnectionFactory>();
builder.Services.AddSingleton(_ => UiDefinitionValidator.CreateDefault());
builder.Services.AddSingleton<UiDefinitionStore>();
builder.Services.AddSingleton<IUiDefinitionSnapshotReader>(sp => sp.GetRequiredService<UiDefinitionStore>());
builder.Services.AddDefinitionSchemaValidator();
builder.Services.AddDefinitionSemanticValidators();
builder.Services.AddDefinitionInfrastructure();
builder.Services.AddSingleton(DefaultFieldTypeRegistry.Create());
builder.Services.AddScoped<DefinitionValidationCoordinator>();
builder.Services.AddScoped<ComputedDefinitionSnapshotBuilder>();
builder.Services.AddScoped<DefinitionPackageImporter>();
builder.Services.AddBusinessDataApplication();
builder.Services.AddBusinessDataInfrastructure();
builder.Services.AddAuthorizationApplication();
builder.Services.AddAuthorizationInfrastructure();
builder.Services.AddSingleton<IQueryCursorProtector>(sp =>
    new HmacQueryCursorProtector(
        StartupSecurityValidator.ResolveCursorSigningKey(
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<IHostEnvironment>())));
builder.Services.AddQueryApplication();
builder.Services.AddScoped<ComputedFieldDisplayProjector>();
builder.Services.AddQueryInfrastructure();
builder.Services.AddScoped<QueryBindingRuntime>();
builder.Services.AddOperationApplication();
builder.Services.AddOperationInfrastructure();
builder.Services.AddWorkflowApplication();
builder.Services.AddWorkflowInfrastructure();
builder.Services.AddSingleton<IBusinessModuleSchemaValidator>(_ => JsonBusinessModuleSchemaValidator.CreateDefault());
builder.Services.AddScoped<IBusinessModuleVersionReferenceResolver, BusinessModuleVersionReferenceResolver>();
builder.Services.AddScoped<BusinessModuleDraftCompiler>();
builder.Services.AddScoped<BusinessModuleDraftService>();
builder.Services.AddScoped<IBusinessModuleDraftRepository, PostgresBusinessModuleDraftRepository>();
builder.Services.AddScoped<IBusinessModulePublicationRepository, PostgresBusinessModulePublicationRepository>();

if (string.Equals(
        builder.Configuration["Operation:Outbox:BackgroundEnabled"],
        "true",
        StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHostedService<OutboxDispatcherHostedService>();
}

builder.Services.AddWorkflowTimerWorkerIfEnabled(builder.Configuration);

builder.Services
    .AddAuthentication(AdminAuthenticationDefaults.Scheme)
    .AddScheme<AdminAuthenticationOptions, AdminAuthenticationHandler>(
        AdminAuthenticationDefaults.Scheme,
        _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(PlatformAdminPolicy.Name, PlatformAdminPolicy.Create());
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, PlatformAdminAuthorizationResultHandler>();

var app = builder.Build();

// Validate against the fully composed configuration (appsettings + environment + overrides).
StartupSecurityValidator.Validate(app.Configuration, app.Environment);

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<AuditMiddleware>();

app.MapOpenApi().AllowAnonymous();

app.MapGet("/health", () => Results.Ok(new
{
    status = "healthy",
    service = "lowcode-platform-api",
    api_version = "v1",
    contract_version = "1.0.0",
    timestamp = DateTimeOffset.UtcNow
}))
.AllowAnonymous()
.WithName("HealthCheck");

app.MapApplicationEndpoints();
app.MapDefinitionEndpoints();
app.MapPackageImportEndpoints();
app.MapRuntimeRecordEndpoints();
app.MapRuntimeRelationEndpoints();
app.MapQueryEndpoints();
app.MapOperationEndpoints();
app.MapOperationAuditEndpoints();
app.MapOperationOutboxEndpoints();
app.MapBepEndpoints();
app.MapWorkflowEndpoints();
app.MapBusinessModuleEndpoints();
app.MapIntegrationWorkflowEndpoints();
app.MapUiDefinitionEndpoints();
app.MapResourcePolicyEndpoints();

app.Run();

public partial class Program;
