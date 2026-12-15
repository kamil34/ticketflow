namespace TicketFlow.Domain.Abstractions;

public enum ErrorType
{
    Validation,
    NotFound,
    Conflict,
    Gone,
    Forbidden,
    Unauthorized,
    TooManyRequests,
}

public sealed record Error(string Code, string Message, ErrorType Type)
{
    /// <summary>Optional machine-readable details (e.g. when a ticket was already used), exposed as ProblemDetails extensions.</summary>
    public IReadOnlyDictionary<string, object?>? Metadata { get; init; }

    public static Error Validation(string code, string message) => new(code, message, ErrorType.Validation);
    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);
    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);
    public static Error Gone(string code, string message) => new(code, message, ErrorType.Gone);
    public static Error Forbidden(string code, string message) => new(code, message, ErrorType.Forbidden);
    public static Error Unauthorized(string code, string message) => new(code, message, ErrorType.Unauthorized);
    public static Error TooManyRequests(string code, string message) => new(code, message, ErrorType.TooManyRequests);
}
