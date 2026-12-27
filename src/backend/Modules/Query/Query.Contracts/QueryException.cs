using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Query.Contracts;

public sealed class QueryException : Exception
{
    public QueryException(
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

    public static QueryException BadRequest(string code, string message, IReadOnlyList<Diagnostic>? diagnostics = null) =>
        new(code, message, 400, diagnostics);

    public static QueryException Forbidden(string code, string message, IReadOnlyList<Diagnostic>? diagnostics = null) =>
        new(code, message, 403, diagnostics);

    public static QueryException NotFound(string code, string message) =>
        new(code, message, 404);

    public static QueryException PayloadTooLarge(string message) =>
        new(QueryErrorCodes.QueryRequestSizeExceeded, message, 413);

    public static QueryException Unprocessable(string code, string message, IReadOnlyList<Diagnostic>? diagnostics = null) =>
        new(code, message, 422, diagnostics);

    public static QueryException Timeout(string message, Exception? innerException = null) =>
        new(QueryErrorCodes.QueryTimeout, message, 504, innerException: innerException);
}
