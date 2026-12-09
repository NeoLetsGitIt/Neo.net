using System.ComponentModel.DataAnnotations;
using Neo.Core.Localization;

namespace Neo.Core.Results;

/// <summary>
/// 필드별 검증 오류 모음 → <see cref="Error.Validation"/> (Details = 필드 → 메시지들, 웹에서는 ValidationProblemDetails).
/// 생성 서비스는 요청의 DataAnnotations 를 먼저 검사하고, 손코드 훅(OnValidate)이 규칙을 더한다.
/// 필드 이름은 JSON 이름(camelCase)으로 맞춘다.
/// </summary>
public sealed class ValidationErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public bool IsEmpty => _errors.Count == 0;

    public void Add(string field, string message)
    {
        var key = JsonName(field);
        if (!_errors.TryGetValue(key, out var messages)) _errors[key] = messages = [];
        messages.Add(message);
    }

    /// <summary>DataAnnotations 특성([Required] · [StringLength] · [EnumDataType] …)을 검사해 더한다.</summary>
    public ValidationErrors AddDataAnnotations(object instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true);
        foreach (var result in results)
        {
            var message = result.ErrorMessage ?? NeoText.Get("neo.error.validation");
            var members = result.MemberNames.ToList();
            if (members.Count == 0) Add(string.Empty, message);
            foreach (var member in members) Add(member, message);
        }
        return this;
    }

    /// <summary>오류가 없으면 null.</summary>
    public Error? ToError(string? message = null) => IsEmpty
        ? null
        : Error.Validation(message ?? NeoText.Get("neo.error.validation"), _errors.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()));

    private static string JsonName(string field)
        => field.Length == 0 || char.IsLower(field[0]) ? field : char.ToLowerInvariant(field[0]) + field[1..];
}
