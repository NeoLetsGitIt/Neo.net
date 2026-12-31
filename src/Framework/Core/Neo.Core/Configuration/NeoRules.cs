using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;

namespace Neo.Core.Configuration;

/// <summary>
/// 업무 값(가격 · 확률 · 시간 · 개수) 파일 rules.json 을 읽고 검사한다.
/// 값의 범위는 읽어 담는 클래스에 <see cref="RangeAttribute"/> 등으로 적고, 여러 값을 함께 봐야 하는 것은 <see cref="IValidatableObject"/> 로 적는다.
/// 웹 서버는 Neo.Web 의 AddNeoRules 를 쓴다 (환경 변수로 덮어쓸 수 있다). 여기의 <see cref="Read{T}"/> 는 DLL 에 넣은 파일용.
/// </summary>
public static class NeoRules
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>JSON(설명 // 가능)을 읽고 검사한다. 클래스에 없는 항목은 넘어간다 — 화면과 함께 쓰는 파일에서 서버가 쓰는 것만 담을 수 있다.</summary>
    /// <param name="json">rules.json 의 내용</param>
    /// <param name="name">잘못되었을 때 알릴 파일 이름</param>
    public static T Read<T>(Stream json, string name = "rules.json") where T : class
    {
        T rules;
        try
        {
            rules = JsonSerializer.Deserialize<T>(json, Json) ?? throw new InvalidOperationException($"{name} 이 비어 있습니다.");
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException($"{name} 을 읽을 수 없습니다: {e.Message}", e);
        }

        Check(rules, name);
        return rules;
    }

    /// <summary>잘못된 값이 있으면 항목 이름을 모두 적어 던진다 (서버가 시작하지 않는다).</summary>
    public static void Check(object rules, string name = "rules.json")
    {
        var problems = Problems(rules);
        if (problems.Count > 0)
            throw new InvalidOperationException($"{name} 의 값이 잘못되었습니다.{string.Concat(problems.Select(p => $"\n- {p}"))}");
    }

    /// <summary>잘못된 곳들 ("coins.sellRate: 0 이상 1 이하여야 합니다 (지금 -3)").</summary>
    public static IReadOnlyList<string> Problems(object rules)
    {
        var problems = new List<string>();
        Visit(rules, "", problems);
        return problems;
    }

    private static void Visit(object? value, string path, List<string> problems)
    {
        if (value is null or string || value.GetType() is { IsValueType: true, IsPrimitive: true } or { IsEnum: true }) return;
        if (value is IDictionary map)
        {
            foreach (DictionaryEntry entry in map) Visit(entry.Value, Join(path, $"{entry.Key}"), problems);
            return;
        }

        if (value is IEnumerable list)
        {
            var i = 0;
            foreach (var item in list) Visit(item, Join(path, $"{i++}"), problems);
            return;
        }

        if (value.GetType().Namespace?.StartsWith("System", StringComparison.Ordinal) == true) return;   // TimeSpan · decimal 등은 값 하나다
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
        {
            var (inner, at) = (property.GetValue(value), Join(path, JsonNamingPolicy.CamelCase.ConvertName(property.Name)));
            foreach (var rule in property.GetCustomAttributes<ValidationAttribute>())
            {
                if (rule.IsValid(inner)) continue;
                problems.Add(rule switch
                {
                    RangeAttribute range => $"{at}: {range.Minimum} 이상 {range.Maximum} 이하여야 합니다 (지금 {inner})",
                    RequiredAttribute => $"{at}: 값이 없습니다",
                    _ => $"{at}: {rule.FormatErrorMessage(property.Name)}",
                });
            }

            Visit(inner, at, problems);
        }

        if (value is IValidatableObject whole)
            problems.AddRange(whole.Validate(new ValidationContext(value)).Select(r => path == "" ? r.ErrorMessage! : $"{path}: {r.ErrorMessage}"));
    }

    private static string Join(string path, string name) => path == "" ? name : $"{path}.{name}";
}
