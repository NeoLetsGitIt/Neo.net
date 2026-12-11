using System.Globalization;
using System.Text;

namespace Neo.Client;

/// <summary>
/// 목록 응답 한 페이지 — 서버의 <c>PagedResult&lt;T&gt;</c> (Neo.Core.Paging) 와 같은 JSON 모양.
/// 생성 C# 클라이언트(neo-codegen 의 client 출력)의 ListAsync 가 돌려준다.
/// </summary>
public sealed class ApiPage<T>
{
    public IReadOnlyList<T> Items { get; set; } = Array.Empty<T>();

    /// <summary>1부터 시작하는 페이지 번호.</summary>
    public int Page { get; set; }

    public int Size { get; set; }

    /// <summary>조건에 맞는 전체 건수.</summary>
    public long TotalCount { get; set; }

    public int TotalPages => Size <= 0 ? 0 : (int)((TotalCount + Size - 1) / Size);

    public bool HasNext => Page < TotalPages;
}

/// <summary>
/// 쿼리 문자열 만들기: null 은 빼고, 값은 서버(ASP.NET Core 최소 API)의 바인딩 형식으로 — 숫자 · 시각은 고정 문화권, 날짜는 yyyy-MM-dd,
/// enum 은 숫자, bool 은 true/false, 여러 값은 같은 이름을 반복한다 (<c>?priority=1&amp;priority=2</c>).
/// </summary>
public sealed class NeoQuery
{
    private readonly StringBuilder _query = new();

    public NeoQuery Add(string name, object? value)
    {
        if (value is null) return this;
        var text = Format(value);
        if (text is null) return this;
        _query.Append(_query.Length == 0 ? '?' : '&').Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(text));
        return this;
    }

    /// <summary>여러 값 — 같은 이름으로 반복한다. null 이나 빈 목록이면 넣지 않는다.</summary>
    public NeoQuery AddEach<T>(string name, IEnumerable<T>? values)
    {
        if (values is null) return this;
        foreach (var value in values) Add(name, value);
        return this;
    }

    /// <summary>"?a=1&amp;b=2" 또는 "".</summary>
    public override string ToString() => _query.ToString();

    /// <summary>경로 뒤에 붙인다.</summary>
    public string AppendTo(string path) => path + _query;

    public static string? Format(object value) => value switch
    {
        string s => s,
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
#if NET6_0_OR_GREATER
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
#endif
        Enum e => Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}
