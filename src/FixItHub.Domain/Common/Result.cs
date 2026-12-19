namespace FixItHub.Domain.Common;

/// <summary>
/// Outcome of an operation. Expected failures (validation, not found, conflict) are returned as
/// values instead of being thrown as exceptions.
/// </summary>
public class Result
{
    protected Result(bool isSuccess, ResultError error)
    {
        if (isSuccess == (error != ResultError.None))
        {
            throw new ArgumentException("A successful result cannot carry an error, and a failed result must.", nameof(error));
        }

        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public ResultError Error { get; }

    public static Result Success() => new(true, ResultError.None);

    public static Result Failure(ResultError error) => new(false, error);

    public static Result<TValue> Success<TValue>(TValue value) => new(value, true, ResultError.None);

    public static Result<TValue> Failure<TValue>(ResultError error) => new(default, false, error);
}

/// <summary>A <see cref="Result"/> that also carries a value when it succeeded.</summary>
public sealed class Result<TValue> : Result
{
    private readonly TValue? _value;

    internal Result(TValue? value, bool isSuccess, ResultError error)
        : base(isSuccess, error)
    {
        _value = value;
    }

    /// <summary>The value of a successful result. Throws if the result is a failure.</summary>
    public TValue Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException("The value of a failed result cannot be accessed.");
}
