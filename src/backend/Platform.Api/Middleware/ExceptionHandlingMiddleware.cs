using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Api.Middleware;

/// <summary>
/// Converts domain and unexpected exceptions into the unified error envelope
/// <c>{ code, message, correlation_id }</c> (plus optional <c>diagnostics</c> for
/// BusinessData, Authorization and Query errors) without leaking stack traces.
/// </summary>
public sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        CorrelationId.GetOrCreate(context);

        try
        {
            await _next(context);
        }
        catch (BusinessDataException exception)
        {
            await WriteErrorAsync(
                context,
                exception.HttpStatusCode,
                exception.Code,
                exception.Message,
                exception.Diagnostics);
        }
        catch (AuthorizationException exception)
        {
            await WriteErrorAsync(
                context,
                exception.HttpStatusCode,
                exception.Code,
                exception.Message,
                exception.Diagnostics.Count > 0 ? exception.Diagnostics : null);
        }
        catch (QueryException exception)
        {
            await WriteErrorAsync(
                context,
                exception.HttpStatusCode,
                exception.Code,
                exception.Message,
                exception.Diagnostics.Count > 0 ? exception.Diagnostics : null);
        }
        catch (OperationException exception)
        {
            await WriteErrorAsync(
                context,
                exception.HttpStatusCode,
                exception.Code,
                exception.Message,
                ToOperationDiagnostics(exception.Diagnostics));
        }
        catch (WorkflowException exception)
        {
            await WriteErrorAsync(
                context,
                exception.HttpStatusCode,
                exception.Code,
                exception.Message,
                ToWorkflowDiagnostics(exception.Diagnostics));
        }
        catch (DefinitionDomainException exception)
        {
            await WriteErrorAsync(context, exception.HttpStatusCode, exception.Code, exception.Message);
        }
        catch (BadHttpRequestException exception)
        {
            _logger.LogWarning(exception, "Bad HTTP request received.");
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The request body is missing or malformed.");
        }
        catch (JsonException exception)
        {
            _logger.LogWarning(exception, "Invalid JSON payload received.");
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "INVALID_JSON", "The request body is not valid JSON.");
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client aborted the request; there is no response left to write.
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unhandled exception while processing request {Method} {Path}.",
                context.Request.Method, context.Request.Path);
            await WriteErrorAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "INTERNAL_ERROR",
                "An unexpected error occurred while processing the request.");
        }
    }

    private static IReadOnlyList<Diagnostic>? ToWorkflowDiagnostics(IReadOnlyList<WorkflowDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
        {
            return null;
        }

        return diagnostics
            .Select(static diagnostic => new Diagnostic(
                diagnostic.Code,
                diagnostic.Severity switch
                {
                    WorkflowDiagnosticSeverity.Warning => DiagnosticSeverity.Warning,
                    WorkflowDiagnosticSeverity.Info => DiagnosticSeverity.Info,
                    _ => DiagnosticSeverity.Error
                },
                null,
                diagnostic.Path,
                diagnostic.Message))
            .ToList();
    }

    private static IReadOnlyList<Diagnostic>? ToOperationDiagnostics(IReadOnlyList<OperationDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
        {
            return null;
        }

        return diagnostics
            .Select(static diagnostic => new Diagnostic(
                diagnostic.Code,
                diagnostic.Severity switch
                {
                    OperationDiagnosticSeverity.Warning => DiagnosticSeverity.Warning,
                    OperationDiagnosticSeverity.Info => DiagnosticSeverity.Info,
                    _ => DiagnosticSeverity.Error
                },
                null,
                diagnostic.Path,
                diagnostic.Message))
            .ToList();
    }

    private static async Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message,
        IReadOnlyList<Diagnostic>? diagnostics = null)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";

        var correlationId = CorrelationId.GetOrCreate(context);
        context.Response.Headers[CorrelationId.HeaderName] = correlationId;
        var error = new ApiErrorResponse(code, message, correlationId, diagnostics);
        await context.Response.WriteAsJsonAsync(error);
    }
}
