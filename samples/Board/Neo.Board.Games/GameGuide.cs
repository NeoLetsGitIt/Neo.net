using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Neo.Board.Games;

/// <summary>게임마다의 규칙 설명. 글은 문구 파일의 rules.&lt;게임 id&gt;.&lt;번호&gt; 이고, 글 속의 {이름} 은 rules.json 의 값이라 둘이 어긋나지 않는다.</summary>
public static partial class GameGuide
{
    private static readonly JsonNode Values = ReadValues();

    public static IReadOnlyDictionary<string, string[]> All { get; } =
        GameCatalog.All.ToDictionary(g => g.Info.Id, g => Lines(g.Info.Id).ToArray());

    private static IEnumerable<string> Lines(string id)
    {
        for (var i = 1; ; i++)
        {
            var key = $"rules.{id}.{i}";
            var text = BoardText.Get(key);
            if (text == key) yield break;
            yield return Fill(text, key);
        }
    }

    internal static string Fill(string text, string key) => Placeholder().Replace(text, m =>
    {
        var value = m.Groups[1].Value.Split('.').Aggregate((JsonNode?)Values, (node, name) => (node as JsonObject)?[name])
            ?? throw new InvalidOperationException($"문구 {key} 의 {m.Value} 가 rules.json 에 없습니다.");
        var number = value.GetValue<double>() / (m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 1);
        return Math.Round(number, 2).ToString(CultureInfo.InvariantCulture);
    });

    private static JsonNode ReadValues()
    {
        using var stream = typeof(GameGuide).Assembly.GetManifestResourceStream("board-rules.json")!;
        return JsonNode.Parse(stream, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
    }

    [GeneratedRegex(@"\{([\w.-]+)(?:/(\d+))?\}")]
    private static partial Regex Placeholder();
}
