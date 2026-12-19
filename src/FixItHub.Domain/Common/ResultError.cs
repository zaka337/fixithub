namespace FixItHub.Domain.Common;

public enum ErrorType
{
    None = 0,

    /// <summary>The input is invalid (HTTP 400).</summary>
    Validation = 1,

    /// <summary>The thing does not exist (HTTP 404).</summary>
    NotFound = 2,

    /// <summary>The operation conflicts with the current state, e.g. an invalid status transition or a duplicate (HTTP 409).</summary>
    Conflict = 3,

    /// <summary>Not signed in, or the session is not valid (HTTP 401).</summary>
    Unauthorized = 4,

    /// <summary>Signed in, but not allowed to do this (HTTP 403).</summary>
    Forbidden = 5,

    /// <summary>A dependency (for example the AI provider) failed; the caller may retry (HTTP 503).</summary>
    Unavailable = 6,
}

/// <summary>Why an operation failed, in a form the presentation layer maps to an HTTP status code.</summary>
public sealed record ResultError(ErrorType Type, string Description)
{
    public static readonly ResultError None = new(ErrorType.None, string.Empty);

    public static ResultError Validation(string description) => new(ErrorType.Validation, description);

    public static ResultError NotFound(string description) => new(ErrorType.NotFound, description);

    public static ResultError Conflict(string description) => new(ErrorType.Conflict, description);

    public static ResultError Unauthorized(string description) => new(ErrorType.Unauthorized, description);

    public static ResultError Forbidden(string description) => new(ErrorType.Forbidden, description);

    public static ResultError Unavailable(string description) => new(ErrorType.Unavailable, description);
}
