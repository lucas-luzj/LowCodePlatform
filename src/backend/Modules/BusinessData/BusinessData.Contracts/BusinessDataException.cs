using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.BusinessData.Contracts;

public sealed class BusinessDataException : Exception
{
    public string Code { get; }
    public int HttpStatusCode { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public BusinessDataException(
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

    public static BusinessDataException NotFound(string code, string message) =>
        new(code, message, 404);

    public static BusinessDataException Conflict(string code, string message, IReadOnlyList<Diagnostic>? diagnostics = null) =>
        new(code, message, 409, diagnostics);

    public static BusinessDataException PreconditionRequired(string message) =>
        new(BusinessDataErrorCodes.PreconditionRequired, message, 428);

    public static BusinessDataException Unprocessable(string code, string message, IReadOnlyList<Diagnostic>? diagnostics = null) =>
        new(code, message, 422, diagnostics);

    public static BusinessDataException BadRequest(string code, string message, IReadOnlyList<Diagnostic>? diagnostics = null) =>
        new(code, message, 400, diagnostics);

    public static BusinessDataException PayloadTooLarge(string message) =>
        new(BusinessDataErrorCodes.RequestSizeExceeded, message, 413);
}
