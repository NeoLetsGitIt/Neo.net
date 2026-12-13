using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Business.Validation;

public interface IValidator<in T>
{
    ValidationResult Validate(T instance);
}

public sealed class ValidationResult
{
    public static readonly ValidationResult Success = new(new Dictionary<string, string[]>());

    public ValidationResult(IReadOnlyDictionary<string, string[]> errors)
    {
        Errors = errors;
    }

    public IReadOnlyDictionary<string, string[]> Errors { get; }

    public bool IsValid => Errors.Count == 0;

    public Error ToError() => Error.Validation(NeoText.Get("neo.error.validation"), Errors);

    public Result ToResult() => IsValid ? Result.Success() : Result.Failure(ToError());

    public static ValidationResult Merge(IEnumerable<ValidationResult> results)
    {
        var merged = results
            .SelectMany(r => r.Errors)
            .GroupBy(kv => kv.Key)
            .ToDictionary(g => g.Key, g => g.SelectMany(kv => kv.Value).Distinct().ToArray());
        return merged.Count == 0 ? Success : new ValidationResult(merged);
    }
}

/// <summary>
/// 검증기 기반 클래스. 속성명은 호출식에서 자동 추출된다.
/// <code>
/// protected override void Rules(ValidationContext&lt;CreateUser&gt; v, CreateUser x)
/// {
///     v.Required(x.Name).MaxLength(x.Name, 50);
///     v.Email(x.Email);
///     v.Must(x.Age >= 14, "만 14세 이상만 가입할 수 있습니다.", nameof(x.Age));
/// }
/// </code>
/// </summary>
public abstract class ValidatorBase<T> : IValidator<T>
{
    public ValidationResult Validate(T instance)
    {
        var context = new ValidationContext<T>(instance);
        Rules(context, instance);
        return context.ToResult();
    }

    protected abstract void Rules(ValidationContext<T> v, T x);
}

public sealed partial class ValidationContext<T>
{
    private readonly Dictionary<string, List<string>> _errors = new();

    public ValidationContext(T instance)
    {
        Instance = instance;
    }

    public T Instance { get; }

    public ValidationContext<T> AddError(string property, string message)
    {
        if (!_errors.TryGetValue(property, out var list))
            _errors[property] = list = new List<string>();
        list.Add(message);
        return this;
    }

    public ValidationContext<T> Must(bool condition, string message, string property = "")
        => condition ? this : AddError(property, message);

    public ValidationContext<T> Required(object? value, string? message = null, [CallerArgumentExpression(nameof(value))] string expression = "")
    {
        var name = NameOf(expression);
        var empty = value is null || (value is string s && string.IsNullOrWhiteSpace(s)) || (value is Guid g && g == Guid.Empty);
        return empty ? AddError(name, message ?? NeoText.Get("neo.validation.required", name)) : this;
    }

    public ValidationContext<T> MaxLength(string? value, int max, string? message = null, [CallerArgumentExpression(nameof(value))] string expression = "")
    {
        var name = NameOf(expression);
        return value is not null && value.Length > max ? AddError(name, message ?? NeoText.Get("neo.validation.max_length", name, max)) : this;
    }

    public ValidationContext<T> MinLength(string? value, int min, string? message = null, [CallerArgumentExpression(nameof(value))] string expression = "")
    {
        var name = NameOf(expression);
        return value is not null && value.Length < min ? AddError(name, message ?? NeoText.Get("neo.validation.min_length", name, min)) : this;
    }

    public ValidationContext<T> Range<TValue>(TValue value, TValue min, TValue max, string? message = null, [CallerArgumentExpression(nameof(value))] string expression = "")
        where TValue : IComparable<TValue>
    {
        var name = NameOf(expression);
        return value.CompareTo(min) < 0 || value.CompareTo(max) > 0
            ? AddError(name, message ?? NeoText.Get("neo.validation.range", name, min, max))
            : this;
    }

    public ValidationContext<T> Email(string? value, string? message = null, [CallerArgumentExpression(nameof(value))] string expression = "")
    {
        var name = NameOf(expression);
        return !string.IsNullOrEmpty(value) && !EmailRegex().IsMatch(value)
            ? AddError(name, message ?? NeoText.Get("neo.validation.format", name))
            : this;
    }

    public ValidationContext<T> Matches(string? value, Regex pattern, string? message = null, [CallerArgumentExpression(nameof(value))] string expression = "")
    {
        var name = NameOf(expression);
        return !string.IsNullOrEmpty(value) && !pattern.IsMatch(value)
            ? AddError(name, message ?? NeoText.Get("neo.validation.format", name))
            : this;
    }

    public ValidationResult ToResult()
        => _errors.Count == 0
            ? ValidationResult.Success
            : new ValidationResult(_errors.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()));

    /// <summary>"x.Address.City" → "Address.City", "request.Name" → "Name"</summary>
    private static string NameOf(string expression)
    {
        var dot = expression.IndexOf('.');
        return dot >= 0 ? expression[(dot + 1)..] : expression;
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();
}

/// <summary>DI 에 등록된 모든 IValidator&lt;T&gt; 를 실행한다.</summary>
public interface IValidationService
{
    ValidationResult Validate<T>(T instance);
}

public sealed class ValidationService : IValidationService
{
    private readonly IServiceProvider _services;

    public ValidationService(IServiceProvider services)
    {
        _services = services;
    }

    public ValidationResult Validate<T>(T instance)
    {
        var validators = _services.GetServices<IValidator<T>>().ToList();
        return validators.Count == 0
            ? ValidationResult.Success
            : ValidationResult.Merge(validators.Select(v => v.Validate(instance)));
    }
}
