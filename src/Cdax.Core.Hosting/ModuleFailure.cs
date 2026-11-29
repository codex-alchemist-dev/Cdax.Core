namespace Cdax.Core.Hosting;

/// <summary>
/// A managed failure recorded at a module boundary. It is data, not an exception: nothing crosses a module boundary as a throw.
/// </summary>
/// <param name="ModuleId">The module that failed.</param>
/// <param name="ExceptionType">The full type name of the exception, or <c>Blocked</c> when the call was refused without running.</param>
/// <param name="Message">The exception message, or the reason the call was refused.</param>
public sealed record ModuleFailure(string ModuleId, string ExceptionType, string Message);

/// <summary>The result of a call made through a module boundary: the value on success, or the recorded failure.</summary>
/// <typeparam name="T">The value type.</typeparam>
/// <param name="Value">The value, when the call succeeded.</param>
/// <param name="Error">The failure, when the call did not succeed.</param>
public sealed record ContainedResult<T>(T? Value, ModuleFailure? Error)
{
    /// <summary>Whether the call succeeded.</summary>
    public bool Ok => Error is null;
}
