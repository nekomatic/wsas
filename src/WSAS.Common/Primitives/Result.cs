using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace WSAS.Common.Primitives;

/// <summary>
/// Zero-allocation, tag-free 2-way discriminated union (Error on the left, Value on the right).
/// Safe for both cross-project boundaries and high-throughput inner loops.
/// </summary>
/// <remarks>
/// <para>
/// <typeparamref name="TErr"/> and <typeparamref name="TVal"/> must be distinct, non-nullable types that are not
/// cross-assignable (neither assignable to nor from each other) so error and success payloads remain unambiguous.
/// These type-pair rules are documented by contract rather than enforced at runtime to keep hot-path operations zero-overhead.
/// </para>
/// <para>
/// <b>Not <see langword="default"/>-safe:</b> Because this is a value type, <see langword="default"/>
/// (<c>default(Result&lt;TErr, TVal&gt;)</c>, <c>new Result&lt;TErr, TVal&gt;()</c>, or uninitialized fields/array elements)
/// bypasses <see cref="Ok"/> and <see cref="Err"/> and zero-initializes the union as <c>Err(default(TErr)!)</c>.
/// Observing a <see langword="default"/> instance violates the <see langword="notnull"/> constraint on <typeparamref name="TErr"/>
/// and can surface <see langword="null"/> or zeroed fields through <see cref="TryGetError"/>, <see cref="Match{TOut}"/>,
/// <see cref="Match(Action{TVal}, Action{TErr})"/>, <see cref="MapErr{TOutErr}"/>, and <see cref="BindErr{TOutErr}"/>.
/// Always construct instances via <see cref="Ok"/> or <see cref="Err"/>.
/// </para>
/// </remarks>
/// <typeparam name="TErr">
/// Non-nullable error payload type. Must differ from and not be assignable to or from <typeparamref name="TVal"/>.
/// </typeparam>
/// <typeparam name="TVal">
/// Non-nullable success value payload type. Must differ from and not be assignable to or from <typeparamref name="TErr"/>.
/// </typeparam>
[DebuggerNonUserCode]
[DebuggerStepThrough]
public readonly struct Result<TErr, TVal> : IEquatable<Result<TErr, TVal>>
    where TErr : notnull
    where TVal : notnull
{
    private readonly bool _isValue;
    private readonly TErr _error;
    private readonly TVal _value;

    private Result(TVal value)
    {
        _isValue = true;
        _value = value;
        _error = default!;
    }

    private Result(TErr error)
    {
        _isValue = false;
        _error = error;
        _value = default!;
    }

    public static Result<TErr, TVal> Ok(TVal value) => new(value);

    public static Result<TErr, TVal> Err(TErr error) => new(error);

    public bool TryGetValue([MaybeNullWhen(false)] out TVal value)
    {
        if (_isValue)
        {
            value = _value;
            return true;
        }

        value = default;
        return false;
    }

    public bool TryGetError([MaybeNullWhen(false)] out TErr error)
    {
        if (!_isValue)
        {
            error = _error;
            return true;
        }

        error = default;
        return false;
    }

    public TVal ValueOr(TVal fallback) => _isValue ? _value : fallback;

    /// <summary>
    /// Exhaustively transforms the contained value or error into a single output value.
    /// </summary>
    /// <typeparam name="TOut">The output type returned by both branch functions.</typeparam>
    /// <param name="onOk">
    /// Function applied when a value is present. Must be pure, perform no side effects, and throw no exceptions.
    /// </param>
    /// <param name="onErr">
    /// Function applied when an error is present. Must be pure, perform no side effects, and throw no exceptions.
    /// </param>
    /// <returns>The value returned by <paramref name="onOk"/> or <paramref name="onErr"/>.</returns>
    public TOut Match<TOut>(Func<TVal, TOut> onOk, Func<TErr, TOut> onErr)
        => _isValue ? onOk(_value) : onErr(_error);

    /// <summary>
    /// Exhaustively executes an action for the contained value or error.
    /// </summary>
    /// <param name="onOk">Action executed when a value is present. Must throw no exceptions.</param>
    /// <param name="onErr">Action executed when an error is present. Must throw no exceptions.</param>
    public void Match(Action<TVal> onOk, Action<TErr> onErr)
    {
        if (_isValue)
        {
            onOk(_value);
        }
        else
        {
            onErr(_error);
        }
    }

    /// <summary>
    /// Transforms the success value while propagating any error unchanged.
    /// </summary>
    /// <typeparam name="TOut">The mapped success value type.</typeparam>
    /// <param name="map">
    /// Mapping function applied when a value is present. Must be pure, perform no side effects, and throw no exceptions.
    /// </param>
    /// <returns>A new <see cref="Result{TErr, TOut}"/> containing the mapped value or the original error.</returns>
    public Result<TErr, TOut> Map<TOut>(Func<TVal, TOut> map)
        where TOut : notnull
        => _isValue ? Result<TErr, TOut>.Ok(map(_value)) : Result<TErr, TOut>.Err(_error);

    /// <summary>
    /// Transforms the error value while propagating any success value unchanged.
    /// </summary>
    /// <typeparam name="TOutErr">The mapped error type.</typeparam>
    /// <param name="map">
    /// Mapping function applied when an error is present. Must be pure, perform no side effects, and throw no exceptions.
    /// </param>
    /// <returns>A new <see cref="Result{TOutErr, TVal}"/> containing the original value or the mapped error.</returns>
    public Result<TOutErr, TVal> MapErr<TOutErr>(Func<TErr, TOutErr> map)
        where TOutErr : notnull
        => _isValue ? Result<TOutErr, TVal>.Ok(_value) : Result<TOutErr, TVal>.Err(map(_error));

    /// <summary>
    /// Chains a result-producing function onto the success value while propagating any error unchanged.
    /// </summary>
    /// <typeparam name="TOut">The success value type of the returned result.</typeparam>
    /// <param name="bind">
    /// Binding function applied when a value is present. Must be pure, perform no side effects, and throw no exceptions.
    /// </param>
    /// <returns>The result returned by <paramref name="bind"/>, or the original error.</returns>
    public Result<TErr, TOut> Bind<TOut>(Func<TVal, Result<TErr, TOut>> bind)
        where TOut : notnull
        => _isValue ? bind(_value) : Result<TErr, TOut>.Err(_error);

    /// <summary>
    /// Chains a result-producing function onto the error value while propagating any success value unchanged.
    /// </summary>
    /// <typeparam name="TOutErr">The error type of the returned result.</typeparam>
    /// <param name="bind">
    /// Binding function applied when an error is present. Must be pure, perform no side effects, and throw no exceptions.
    /// </param>
    /// <returns>The original success value, or the result returned by <paramref name="bind"/>.</returns>
    public Result<TOutErr, TVal> BindErr<TOutErr>(Func<TErr, Result<TOutErr, TVal>> bind)
        where TOutErr : notnull
        => _isValue ? Result<TOutErr, TVal>.Ok(_value) : bind(_error);

    public bool Equals(Result<TErr, TVal> other) =>
        _isValue == other._isValue &&
        (_isValue
            ? EqualityComparer<TVal>.Default.Equals(_value, other._value)
            : EqualityComparer<TErr>.Default.Equals(_error, other._error));

    public override bool Equals(object? obj) => obj is Result<TErr, TVal> other && Equals(other);

    public override int GetHashCode() =>
        _isValue
            ? HashCode.Combine(true, _value is null ? 0 : EqualityComparer<TVal>.Default.GetHashCode(_value))
            : HashCode.Combine(false, _error is null ? 0 : EqualityComparer<TErr>.Default.GetHashCode(_error));

    public static bool operator ==(Result<TErr, TVal> left, Result<TErr, TVal> right) => left.Equals(right);

    public static bool operator !=(Result<TErr, TVal> left, Result<TErr, TVal> right) => !left.Equals(right);
}
