namespace Neo.Core.Results;

/// <summary>
/// 성공/실패를 명시적으로 표현하는 반환 타입.
/// 예상 가능한 실패(검증, 미존재, 규칙 위반)는 예외 대신 Result 로 반환한다.
/// </summary>
public class Result
{
    protected Result(bool isSuccess, Error error)
    {
        if (isSuccess && error != Error.None)
            throw new ArgumentException("성공 결과에는 오류를 지정할 수 없습니다.", nameof(error));
        if (!isSuccess && error == Error.None)
            throw new ArgumentException("실패 결과에는 오류가 필요합니다.", nameof(error));

        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public Error Error { get; }

    public static Result Success() => new(true, Error.None);

    public static Result Failure(Error error) => new(false, error);

    public static Result<T> Success<T>(T value) => new(value, true, Error.None);

    public static Result<T> Failure<T>(Error error) => new(default, false, error);

    public static implicit operator Result(Error error) => Failure(error);

    public override string ToString() => IsSuccess ? "Success" : $"Failure({Error.Code}: {Error.Message})";
}

public class Result<T> : Result
{
    private readonly T? _value;

    internal Result(T? value, bool isSuccess, Error error) : base(isSuccess, error)
    {
        _value = value;
    }

    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"실패한 결과의 Value 에 접근할 수 없습니다. ({Error.Code})");

    public Result<TOut> Map<TOut>(Func<T, TOut> map)
        => IsSuccess ? Success(map(Value)) : Failure<TOut>(Error);

    public async Task<Result<TOut>> BindAsync<TOut>(Func<T, Task<Result<TOut>>> next)
        => IsSuccess ? await next(Value).ConfigureAwait(false) : Failure<TOut>(Error);

    public T GetValueOrDefault(T defaultValue) => IsSuccess ? Value : defaultValue;

    public static implicit operator Result<T>(Error error) => Failure<T>(error);
}

/// <summary>제네릭 타입 인자로만 결과 타입을 알고 있을 때 실패 결과를 생성한다.</summary>
public static class ResultFactory
{
    public static TResult Failure<TResult>(Error error)
    {
        var type = typeof(TResult);
        if (type == typeof(Result))
            return (TResult)(object)Result.Failure(error);

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Result<>))
        {
            var method = typeof(Result).GetMethods()
                .Single(m => m.Name == nameof(Result.Failure) && m.IsGenericMethodDefinition)
                .MakeGenericMethod(type.GetGenericArguments()[0]);
            return (TResult)method.Invoke(null, new object[] { error })!;
        }

        throw new InvalidOperationException($"{type.Name} 은(는) Result 타입이 아닙니다.");
    }
}
