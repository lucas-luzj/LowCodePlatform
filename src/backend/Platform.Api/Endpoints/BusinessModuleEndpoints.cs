using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.BusinessModule.Application.Services;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record ActivateBusinessModuleRequest(
    [property: JsonPropertyName("publication_id")] Guid? PublicationId,
    [property: JsonPropertyName("expected_activation_revision")] long? ExpectedActivationRevision);

public sealed record SaveBusinessModuleDraftRequest(
    [property: JsonPropertyName("expected_draft_revision")] long ExpectedDraftRevision,
    [property: JsonPropertyName("content")] JsonElement Content,
    [property: JsonPropertyName("content_hash")] string ContentHash);

/// <summary>
/// BusinessModule management surface. Each module action is authorized by A3 against the
/// application-scoped business_module resource; platform-admin authentication is not a bypass.
/// </summary>
public static class BusinessModuleEndpoints
{
    private const string BasePath = "/api/v1/management/applications/{applicationCode}/business-modules";
    private static readonly Regex IdentifierPattern = new("^[a-z][a-z0-9_]{0,149}$", RegexOptions.Compiled);

    public static IEndpointRouteBuilder MapBusinessModuleEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath)
            .WithTags("Management - Business Modules");

        group.MapGet("/{moduleCode}/publications/{publicationId:guid}", GetPublicationAsync)
            .WithName("GetBusinessModulePublication")
            .Produces<BusinessModulePublishedSnapshotRecord>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        group.MapGet("/{moduleCode}/history", GetHistoryAsync)
            .WithName("GetBusinessModulePublicationHistory")
            .Produces<IReadOnlyList<BusinessModulePublishedSnapshotRecord>>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        group.MapGet("/{moduleCode}/versions/{moduleVersion:int}/draft", GetDraftAsync)
            .WithName("GetBusinessModuleDraft")
            .Produces<BusinessModuleDraftRecord>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        group.MapPost("/{moduleCode}/versions/{moduleVersion:int}/draft", SaveDraftAsync)
            .WithName("SaveBusinessModuleDraft")
            .Produces<BusinessModuleDraftSaveResult>(StatusCodes.Status200OK)
            .Produces<BusinessModuleDraftSaveResult>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        group.MapPost("/{moduleCode}/versions/{moduleVersion:int}/validate", ValidateDraftAsync)
            .WithName("ValidateBusinessModuleDraft")
            .Produces<BusinessModuleValidationResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .RequireAuthorization();

        group.MapPost("/{moduleCode}/versions/{moduleVersion:int}/compile-preview", CompileDraftPreviewAsync)
            .WithName("CompileBusinessModuleDraftPreview")
            .Produces<BusinessModuleCompilePreviewResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .RequireAuthorization();

        group.MapPost("/{moduleCode}/activate", ActivateAsync)
            .WithName("ActivateBusinessModule")
            .Produces<BusinessModuleActivationPointerRecord>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        endpoints.MapGet(
                "/api/v1/runtime/applications/{applicationCode}/business-modules/{moduleCode}",
                GetActivePublicationAsync)
            .WithTags("Runtime - Business Modules")
            .WithName("GetActiveBusinessModulePublication")
            .Produces<BusinessModuleActivePublicationRecord>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> GetPublicationAsync(
        string applicationCode,
        string moduleCode,
        Guid publicationId,
        HttpContext context,
        IApplicationRepository applications,
        IBusinessModulePublicationRepository publications,
        IAuthorizationService authorizationService,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequirePrincipalContext(context);
        if (!IsValidIdentifier(applicationCode)
            || !IsValidIdentifier(moduleCode)
            || publicationId == Guid.Empty)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "applicationCode, moduleCode and publicationId are required.",
                StatusCodes.Status400BadRequest);
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false);
        if (application is null)
        {
            throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var decision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        application.Id,
                        AuthorizationContractConstants.ResourceTypeBusinessModule,
                        moduleCode),
                    AuthorizationContractConstants.ActionReadPublication,
                    CorrelationId.GetOrCreate(context)),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(decision, AuthorizationContractConstants.ActionReadPublication);

        var publication = await publications.GetPublicationAsync(
            publicationId,
            cancellationToken).ConfigureAwait(false);
        if (publication is null
            || !string.Equals(publication.ApplicationCode, application.ApplicationCode, StringComparison.Ordinal)
            || !string.Equals(publication.ModuleCode, moduleCode, StringComparison.Ordinal))
        {
            throw DefinitionDomainException.NotFound(
                "BUSINESS_MODULE_PUBLICATION_NOT_FOUND",
                "BusinessModule publication was not found.");
        }

        await auditTrail.RecordAsync(
            new AuditEventRecord(
                principal.PrincipalId,
                principal.ActiveDepartmentId,
                "business_module.read_publication",
                AuthorizationContractConstants.ResourceTypeBusinessModule,
                $"{application.ApplicationCode}/{moduleCode}",
                "Succeeded",
                CorrelationId.GetOrCreate(context),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["publication_id"] = publicationId.ToString("D"),
                    ["module_version"] = publication.ModuleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }),
            cancellationToken).ConfigureAwait(false);

        return Results.Ok(publication);
    }

    private static async Task<IResult> GetHistoryAsync(
        string applicationCode,
        string moduleCode,
        int? limit,
        HttpContext context,
        IApplicationRepository applications,
        IBusinessModulePublicationRepository publications,
        IAuthorizationService authorizationService,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequirePrincipalContext(context);
        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(moduleCode))
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "applicationCode and moduleCode are required.",
                StatusCodes.Status400BadRequest);
        }

        var requestedLimit = limit ?? BusinessModuleContractConstants.MaxPublicationHistoryItems;
        if (requestedLimit is < 1 or > BusinessModuleContractConstants.MaxPublicationHistoryItems)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                $"limit must be between 1 and {BusinessModuleContractConstants.MaxPublicationHistoryItems}.",
                StatusCodes.Status400BadRequest);
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false);
        if (application is null)
        {
            throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var decision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        application.Id,
                        AuthorizationContractConstants.ResourceTypeBusinessModule,
                        moduleCode),
                    AuthorizationContractConstants.ActionReadHistory,
                    CorrelationId.GetOrCreate(context)),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(decision, AuthorizationContractConstants.ActionReadHistory);

        var history = await publications.ListPublicationsAsync(
            application.ApplicationCode,
            moduleCode,
            requestedLimit,
            cancellationToken).ConfigureAwait(false);
        await auditTrail.RecordAsync(
            new AuditEventRecord(
                principal.PrincipalId,
                principal.ActiveDepartmentId,
                "business_module.read_history",
                AuthorizationContractConstants.ResourceTypeBusinessModule,
                $"{application.ApplicationCode}/{moduleCode}",
                "Succeeded",
                CorrelationId.GetOrCreate(context),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["publication_count"] = history.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["limit"] = requestedLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }),
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(history);
    }

    private static async Task<IResult> GetDraftAsync(
        string applicationCode,
        string moduleCode,
        int moduleVersion,
        HttpContext context,
        IApplicationRepository applications,
        IBusinessModuleDraftRepository drafts,
        IAuthorizationService authorizationService,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        // Resolve identity before validating identifiers or looking up the target, then authorize
        // the exact application/module pair before reading draft existence or content.
        var principal = AdminIdentity.RequirePrincipalContext(context);
        if (!IsValidIdentifier(applicationCode)
            || !IsValidIdentifier(moduleCode)
            || moduleVersion < 1)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "applicationCode, moduleCode and positive moduleVersion are required.",
                StatusCodes.Status400BadRequest);
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false);
        if (application is null)
        {
            throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var decision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        application.Id,
                        AuthorizationContractConstants.ResourceTypeBusinessModule,
                        moduleCode),
                    AuthorizationContractConstants.ActionReadDraft,
                    CorrelationId.GetOrCreate(context)),
                cancellationToken)
            .ConfigureAwait(false);

        ThrowIfNotPermitted(decision, AuthorizationContractConstants.ActionReadDraft);

        var draft = await drafts.GetDraftAsync(
                application.ApplicationCode,
                moduleCode,
                moduleVersion,
                cancellationToken)
            .ConfigureAwait(false);

        if (draft is null)
        {
            throw DefinitionDomainException.NotFound(
                "BUSINESS_MODULE_DRAFT_NOT_FOUND",
                $"Draft '{moduleCode}' version {moduleVersion} was not found.");
        }

        await auditTrail.RecordAsync(
            new AuditEventRecord(
                principal.PrincipalId,
                principal.ActiveDepartmentId,
                "business_module.read_draft",
                AuthorizationContractConstants.ResourceTypeBusinessModule,
                $"{application.ApplicationCode}/{moduleCode}",
                "Succeeded",
                CorrelationId.GetOrCreate(context),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["module_version"] = moduleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["draft_revision"] = draft.DraftRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["content_hash"] = draft.ContentHash
                }),
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(draft);
    }

    private static async Task<IResult> SaveDraftAsync(
        string applicationCode,
        string moduleCode,
        int moduleVersion,
        SaveBusinessModuleDraftRequest request,
        HttpContext context,
        IApplicationRepository applications,
        BusinessModuleDraftService drafts,
        IAuthorizationService authorizationService,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequirePrincipalContext(context);
        ValidateModuleRoute(applicationCode, moduleCode, moduleVersion);

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false);
        if (application is null)
        {
            throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var saveAction = request.ExpectedDraftRevision == 0
            ? AuthorizationContractConstants.ActionCreate
            : AuthorizationContractConstants.ActionEditDraft;
        var decision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        application.Id,
                        AuthorizationContractConstants.ResourceTypeBusinessModule,
                        moduleCode),
                    saveAction,
                    CorrelationId.GetOrCreate(context)),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(decision, saveAction);

        var result = await drafts.SaveDraftAsync(
            new BusinessModuleDraftWriteRequest(
                application.ApplicationCode,
                moduleCode,
                moduleVersion,
                request.ExpectedDraftRevision,
                request.Content,
                request.ContentHash),
            cancellationToken).ConfigureAwait(false);
        if (result.Saved)
        {
            await auditTrail.RecordAsync(
                new AuditEventRecord(
                    principal.PrincipalId,
                    principal.ActiveDepartmentId,
                    request.ExpectedDraftRevision == 0 ? "business_module.create" : "business_module.edit_draft",
                    AuthorizationContractConstants.ResourceTypeBusinessModule,
                    $"{application.ApplicationCode}/{moduleCode}",
                    "Succeeded",
                    CorrelationId.GetOrCreate(context),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["module_version"] = moduleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["draft_revision"] = (result.Draft?.DraftRevision ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["content_hash"] = result.Draft?.ContentHash ?? string.Empty
                    }),
                cancellationToken).ConfigureAwait(false);
        }
        return result.Saved ? Results.Ok(result) : Results.BadRequest(result);
    }

    private static async Task<IResult> ValidateDraftAsync(
        string applicationCode,
        string moduleCode,
        int moduleVersion,
        JsonElement content,
        HttpContext context,
        IApplicationRepository applications,
        BusinessModuleDraftCompiler compiler,
        IAuthorizationService authorizationService,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequirePrincipalContext(context);
        ValidateModuleRoute(applicationCode, moduleCode, moduleVersion);
        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null)
            throw DefinitionDomainException.NotFound(DiagnosticCode.ApplicationNotFound, $"Application '{applicationCode}' was not found.");

        var decision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(application.Id, AuthorizationContractConstants.ResourceTypeBusinessModule, moduleCode),
                    AuthorizationContractConstants.ActionValidate,
                    CorrelationId.GetOrCreate(context)),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(decision, AuthorizationContractConstants.ActionValidate);

        var definition = content.Deserialize<BusinessModuleDefinition>();
        if (definition is null
            || !string.Equals(definition.ApplicationCode, application.ApplicationCode, StringComparison.Ordinal)
            || !string.Equals(definition.ModuleCode, moduleCode, StringComparison.Ordinal)
            || definition.ModuleVersion != moduleVersion)
        {
            return Results.BadRequest(new BusinessModuleValidationResult(
                false,
                [new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.InvalidDefinition,
                    "Draft content identity does not match the authorized application/module route.")]));
        }

        var validation = await compiler.ValidateDraftAsync(content, cancellationToken).ConfigureAwait(false);
        await auditTrail.RecordAsync(
            new AuditEventRecord(
                principal.PrincipalId,
                principal.ActiveDepartmentId,
                "business_module.validate",
                AuthorizationContractConstants.ResourceTypeBusinessModule,
                $"{application.ApplicationCode}/{moduleCode}",
                validation.IsValid ? "Succeeded" : "Rejected",
                CorrelationId.GetOrCreate(context),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["module_version"] = moduleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["diagnostic_count"] = validation.Diagnostics.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }),
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(validation);
    }

    private static async Task<IResult> CompileDraftPreviewAsync(
        string applicationCode,
        string moduleCode,
        int moduleVersion,
        System.Text.Json.JsonElement content,
        HttpContext context,
        IApplicationRepository applications,
        BusinessModuleDraftCompiler compiler,
        IAuthorizationService authorizationService,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequirePrincipalContext(context);
        ValidateModuleRoute(applicationCode, moduleCode, moduleVersion);
        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null)
            throw DefinitionDomainException.NotFound(DiagnosticCode.ApplicationNotFound, $"Application '{applicationCode}' was not found.");

        var decision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(application.Id, AuthorizationContractConstants.ResourceTypeBusinessModule, moduleCode),
                    AuthorizationContractConstants.ActionReadDraft,
                    CorrelationId.GetOrCreate(context)),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(decision, AuthorizationContractConstants.ActionReadDraft);

        var definition = content.Deserialize<BusinessModuleDefinition>();
        if (definition is null
            || !string.Equals(definition.ApplicationCode, application.ApplicationCode, StringComparison.Ordinal)
            || !string.Equals(definition.ModuleCode, moduleCode, StringComparison.Ordinal)
            || definition.ModuleVersion != moduleVersion)
        {
            return Results.BadRequest(new BusinessModuleCompilePreviewResult(
                false,
                null,
                null,
                [new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.InvalidDefinition,
                    "Draft content identity does not match the authorized application/module route.")]));
        }

        var preview = await compiler.CompilePreviewAsync(content, cancellationToken).ConfigureAwait(false);
        await auditTrail.RecordAsync(
            new AuditEventRecord(
                principal.PrincipalId,
                principal.ActiveDepartmentId,
                "business_module.compile_preview",
                AuthorizationContractConstants.ResourceTypeBusinessModule,
                $"{application.ApplicationCode}/{moduleCode}",
                preview.IsValid ? "Succeeded" : "Rejected",
                CorrelationId.GetOrCreate(context),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["module_version"] = moduleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["diagnostic_count"] = preview.Diagnostics.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }),
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(preview);
    }

    private static void ValidateModuleRoute(string applicationCode, string moduleCode, int moduleVersion)
    {
        if (!IsValidIdentifier(applicationCode)
            || !IsValidIdentifier(moduleCode)
            || moduleVersion < 1)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "applicationCode, moduleCode and positive moduleVersion are required.",
                StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> GetPublicationAsync(
        string applicationCode,
        string moduleCode,
        Guid publicationId,
        HttpContext context,
        IApplicationRepository applications,
        IBusinessModulePublicationRepository publications,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequirePrincipalContext(context);
        if (!IsValidIdentifier(applicationCode)
            || !IsValidIdentifier(moduleCode)
            || publicationId == Guid.Empty)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "applicationCode, moduleCode and publicationId are required.",
                StatusCodes.Status400BadRequest);
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false);
        if (application is null)
        {
            throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var decision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        application.Id,
                        AuthorizationContractConstants.ResourceTypeBusinessModule,
                        moduleCode),
                    AuthorizationContractConstants.ActionReadPublication,
                    CorrelationId.GetOrCreate(context)),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(decision, AuthorizationContractConstants.ActionReadPublication);

        var publication = await publications.GetPublicationAsync(publicationId, cancellationToken)
            .ConfigureAwait(false);
        if (publication is null
            || !string.Equals(publication.ApplicationCode, application.ApplicationCode, StringComparison.Ordinal)
            || !string.Equals(publication.ModuleCode, moduleCode, StringComparison.Ordinal))
        {
            throw DefinitionDomainException.NotFound(
                "BUSINESS_MODULE_PUBLICATION_NOT_FOUND",
                $"Publication '{publicationId:D}' was not found for module '{moduleCode}'.");
        }

        return Results.Ok(publication);
    }

    private static async Task<IResult> ActivateAsync(
        string applicationCode,
        string moduleCode,
        ActivateBusinessModuleRequest? request,
        HttpContext context,
        IApplicationRepository applications,
        IBusinessModulePublicationRepository publications,
        IAuthorizationService authorizationService,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequirePrincipalContext(context);
        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(moduleCode))
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "applicationCode and moduleCode are required.",
                StatusCodes.Status400BadRequest);
        }

        if (request?.PublicationId is not { } publicationId
            || publicationId == Guid.Empty
            || request.ExpectedActivationRevision is not { } expectedRevision
            || expectedRevision < 0)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "publication_id and non-negative expected_activation_revision are required.",
                StatusCodes.Status400BadRequest);
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false);
        if (application is null)
        {
            throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var decision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        application.Id,
                        AuthorizationContractConstants.ResourceTypeBusinessModule,
                        moduleCode),
                    AuthorizationContractConstants.ActionActivate,
                    CorrelationId.GetOrCreate(context)),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(decision, AuthorizationContractConstants.ActionActivate);

        var publication = await publications.GetPublicationAsync(publicationId, cancellationToken)
            .ConfigureAwait(false);
        if (publication is null
            || !string.Equals(publication.ApplicationCode, application.ApplicationCode, StringComparison.Ordinal)
            || !string.Equals(publication.ModuleCode, moduleCode, StringComparison.Ordinal))
        {
            throw DefinitionDomainException.NotFound(
                "BUSINESS_MODULE_PUBLICATION_NOT_FOUND",
                $"Publication '{publicationId:D}' was not found for module '{moduleCode}'.");
        }

        try
        {
            var activation = await publications.ActivateAsync(
                    application.ApplicationCode,
                    moduleCode,
                    publicationId,
                    expectedRevision,
                    principal.PrincipalId,
                    cancellationToken)
                .ConfigureAwait(false);
            await auditTrail.RecordAsync(
                new AuditEventRecord(
                    principal.PrincipalId,
                    principal.ActiveDepartmentId,
                    "business_module.activate",
                    AuthorizationContractConstants.ResourceTypeBusinessModule,
                    $"{application.ApplicationCode}/{moduleCode}",
                    "Succeeded",
                    CorrelationId.GetOrCreate(context),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["publication_id"] = publicationId.ToString("D"),
                        ["activation_revision"] = activation.ActivationRevision.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    }),
                cancellationToken).ConfigureAwait(false);
            return Results.Ok(activation);
        }
        catch (BusinessModuleActivationConcurrencyException exception)
        {
            throw new DefinitionDomainException(
                "BUSINESS_MODULE_ACTIVATION_CONFLICT",
                exception.Message,
                StatusCodes.Status409Conflict);
        }
    }

    private static async Task<IResult> GetActivePublicationAsync(
        string applicationCode,
        string moduleCode,
        HttpContext context,
        IApplicationRepository applications,
        IBusinessModulePublicationRepository publications,
        IAuthorizationService authorizationService,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        // Runtime resolves only the exact activation pointer. No latest-publication fallback.
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(moduleCode))
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "applicationCode and moduleCode are required.",
                StatusCodes.Status400BadRequest);
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false);
        if (application is null
            || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var correlationId = CorrelationId.GetOrCreate(context);
        var applicationDecision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        application.Id,
                        AuthorizationContractConstants.ResourceTypeApplication,
                        application.ApplicationCode),
                    AuthorizationContractConstants.ActionAccess,
                    correlationId),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(applicationDecision, AuthorizationContractConstants.ActionAccess);

        var moduleDecision = await authorizationService.EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        application.Id,
                        AuthorizationContractConstants.ResourceTypeBusinessModule,
                        moduleCode),
                    AuthorizationContractConstants.ActionReadPublication,
                    correlationId),
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfNotPermitted(moduleDecision, AuthorizationContractConstants.ActionReadPublication);

        var active = await publications.ResolveActivePublicationAsync(
                application.ApplicationCode,
                moduleCode,
                cancellationToken)
            .ConfigureAwait(false);
        if (active is null)
        {
            throw DefinitionDomainException.NotFound(
                "BUSINESS_MODULE_NOT_ACTIVE",
                $"BusinessModule '{moduleCode}' has no active publication.");
        }

        await auditTrail.RecordAsync(
            new AuditEventRecord(
                principal.PrincipalId,
                principal.ActiveDepartmentId,
                "business_module.read_active_publication",
                AuthorizationContractConstants.ResourceTypeBusinessModule,
                $"{application.ApplicationCode}/{moduleCode}",
                "Succeeded",
                correlationId,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["publication_id"] = active.Publication.PublicationId.ToString("D"),
                    ["module_version"] = active.Publication.ModuleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }),
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(active);
    }

    private static bool IsValidIdentifier(string value) =>
        !string.IsNullOrWhiteSpace(value) && IdentifierPattern.IsMatch(value);

    private static void ThrowIfNotPermitted(ResourceAuthorizationDecision decision, string action)
    {
        if (decision.Decision == AuthorizationDecisionType.Indeterminate)
        {
            if (decision.ReasonCodes.Any(code =>
                    string.Equals(code, AuthorizationContractConstants.ReasonPolicyStoreUnavailable, StringComparison.Ordinal)
                    || string.Equals(code, AuthorizationContractConstants.ReasonPolicyRevisionUnavailable, StringComparison.Ordinal)))
            {
                throw AuthorizationException.ServiceUnavailable(
                    "Authorization service is temporarily unavailable.");
            }

            throw AuthorizationException.ResourceIndeterminate(
                "BusinessModule authorization could not be determined.");
        }

        if (!decision.IsPermitted)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                $"The principal is not authorized to perform BusinessModule action '{action}'.");
        }
    }
}
