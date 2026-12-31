using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Authorization.Contracts;

public sealed class AuthorizationException : Exception
{
    public AuthorizationException(
        string code,
        string message,
        int httpStatusCode,
        IReadOnlyList<Diagnostic>? diagnostics = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        HttpStatusCode = httpStatusCode;
        Diagnostics = diagnostics ?? [];
    }

    public string Code { get; }
    public int HttpStatusCode { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public static AuthorizationException Unauthorized(string message) =>
        new(AuthorizationErrorCodes.Unauthorized, message, 401);

    public static AuthorizationException Forbidden(string code, string message, IReadOnlyList<Diagnostic>? diagnostics = null) =>
        new(code, message, 403, diagnostics);

    public static AuthorizationException Indeterminate(string message) =>
        new(AuthorizationErrorCodes.Indeterminate, message, 403);

    public static AuthorizationException PolicyInvalid(string message) =>
        new(AuthorizationErrorCodes.PolicyInvalid, message, 422);

    public static AuthorizationException ServiceUnavailable(string message, Exception? innerException = null) =>
        new(AuthorizationErrorCodes.ServiceUnavailable, message, 503, innerException: innerException);

    public static AuthorizationException ResourceIndeterminate(string message, Exception? innerException = null) =>
        new(AuthorizationErrorCodes.Indeterminate, message, 503, innerException: innerException);

    public static AuthorizationException ApplicationAccessDenied(string message) =>
        new(AuthorizationErrorCodes.ApplicationAccessDenied, message, 403);

    public static AuthorizationException PageAccessDenied(string message) =>
        new(AuthorizationErrorCodes.PageAccessDenied, message, 403);

    public static AuthorizationException ResourceMismatch(string message) =>
        new(AuthorizationErrorCodes.ResourceMismatch, message, 404);

    public static AuthorizationException PolicyConflict(string message) =>
        new(AuthorizationErrorCodes.PolicyConflict, message, 409);

    public static AuthorizationException PolicyNotFound(string message) =>
        new(AuthorizationErrorCodes.PolicyNotFound, message, 404);
}
