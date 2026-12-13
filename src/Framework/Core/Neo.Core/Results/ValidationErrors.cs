using System.ComponentModel.DataAnnotations;
using System.Reflection;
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

    /// <summary>
    /// DataAnnotations 특성([Required] · [StringLength] · [MinLength] · [EnumDataType] …)을 검사해 더한다.
    /// 메시지는 현재 문화권의 NeoText (<c>neo.validation.value_*</c>) — 필드 옆에 보이므로 필드 이름은 넣지 않는다.
    /// 특성에 ErrorMessage · 리소스를 직접 준 것은 그 메시지를 쓴다. 속성 오류가 없을 때만 클래스 특성 · IValidatableObject 를 검사한다 (Validator 와 같은 순서).
    /// </summary>
    public ValidationErrors AddDataAnnotations(object instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var type = instance.GetType();
        var context = new ValidationContext(instance);
        var failed = false;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
            // Validator 처럼 [Required] 먼저 — 실패하면 그 속성의 나머지 특성은 건너뛴다
            var attributes = property.GetCustomAttributes<ValidationAttribute>(inherit: true)
                .OrderBy(a => a is RequiredAttribute ? 0 : 1).ToList();
            if (attributes.Count == 0) continue;
            var value = property.GetValue(instance);
            context.MemberName = property.Name;
            context.DisplayName = property.Name;
            foreach (var attribute in attributes)
            {
                if (attribute.GetValidationResult(value, context) is not { } result) continue;
                Add(property.Name, Localize(attribute) ?? result.ErrorMessage ?? NeoText.Get("neo.error.validation"));
                failed = true;
                if (attribute is RequiredAttribute) break;
            }
        }
        if (failed) return this;

        context.MemberName = null;
        context.DisplayName = type.Name;
        var results = new List<ValidationResult>();
        foreach (var attribute in type.GetCustomAttributes<ValidationAttribute>(inherit: true))
            if (attribute.GetValidationResult(instance, context) is { } result) results.Add(result);
        if (results.Count == 0 && instance is IValidatableObject validatable) results.AddRange(validatable.Validate(context));
        foreach (var result in results)
        {
            var message = result.ErrorMessage ?? NeoText.Get("neo.error.validation");
            var members = result.MemberNames.ToList();
            if (members.Count == 0) Add(string.Empty, message);
            foreach (var member in members) Add(member, message);
        }
        return this;
    }

    /// <summary>기본 메시지를 쓰는 특성이면 현재 문화권 메시지, 메시지를 직접 준 특성이면 null (그 메시지를 쓴다).</summary>
    private static string? Localize(ValidationAttribute attribute)
    {
        if (attribute.ErrorMessage is not null || attribute.ErrorMessageResourceType is not null) return null;
        return attribute switch
        {
            RequiredAttribute => NeoText.Get("neo.validation.value_required"),
            StringLengthAttribute { MinimumLength: > 0 } s => NeoText.Get("neo.validation.value_length", s.MinimumLength, s.MaximumLength),
            StringLengthAttribute s => NeoText.Get("neo.validation.value_max_length", s.MaximumLength),
            MaxLengthAttribute m => NeoText.Get("neo.validation.value_max_length", m.Length),
            MinLengthAttribute m => NeoText.Get("neo.validation.value_min_length", m.Length),
            RangeAttribute r => NeoText.Get("neo.validation.value_range", r.Minimum, r.Maximum),
            EnumDataTypeAttribute or RegularExpressionAttribute or EmailAddressAttribute or UrlAttribute or PhoneAttribute
                => NeoText.Get("neo.validation.value_invalid"),
            _ => null,
        };
    }

    /// <summary>오류가 없으면 null.</summary>
    public Error? ToError(string? message = null) => IsEmpty
        ? null
        : Error.Validation(message ?? NeoText.Get("neo.error.validation"), _errors.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()));

    private static string JsonName(string field)
        => field.Length == 0 || char.IsLower(field[0]) ? field : char.ToLowerInvariant(field[0]) + field[1..];
}
