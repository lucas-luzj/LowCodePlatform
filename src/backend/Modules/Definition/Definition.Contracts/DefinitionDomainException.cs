namespace LowCodePlatform.Definition.Contracts;

public sealed class DefinitionDomainException : Exception
{
    public string Code { get; }
    public int HttpStatusCode { get; }

    public DefinitionDomainException(string code, string message, int httpStatusCode, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        HttpStatusCode = httpStatusCode;
    }

    public static DefinitionDomainException NotFound(string code, string message) =>
        new(code, message, 404);

    public static DefinitionDomainException Conflict(string code, string message) =>
        new(code, message, 409);

    public static DefinitionDomainException PreconditionRequired(string message) =>
        new(DiagnosticCode.PreconditionRequired, message, 428);

    public static DefinitionDomainException Unprocessable(string code, string message) =>
        new(code, message, 422);
}
