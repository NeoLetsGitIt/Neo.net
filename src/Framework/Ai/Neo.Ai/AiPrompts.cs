using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Neo.Ai;

/// <summary>
/// AI 지시문 파일. 서버 폴더의 <c>prompts/</c> 에 글 파일로 두고 이름으로 읽는다 — 부를 때마다 읽으므로 고치면 다음 요청부터 바뀐다. 설정 폴더(Neo:Settings:Path)의 <c>prompts/</c> 에 같은 이름의 파일이 있으면 그것을 쓴다.
/// 글 안의 <c>{이름}</c> 자리는 코드가 준 값으로 채운다. 값이 없는 자리가 남으면 그대로 보내지 않고 오류를 낸다.
/// </summary>
public sealed partial class AiPrompts(IHostEnvironment environment, IConfiguration? configuration = null)
{
    public const string Folder = "prompts";

    private readonly string _edited = Path.Combine(Path.GetFullPath(configuration?["Neo:Settings:Path"] ?? "settings", Path.GetFullPath(environment.ContentRootPath)), Folder);

    /// <param name="file">확장자까지 (예: "look.md", "look.schema.json")</param>
    public string Get(string file, params (string Name, object? Value)[] values)
    {
        var text = File.ReadAllText(File.Exists(Path.Combine(_edited, file)) ? Path.Combine(_edited, file) : Path.Combine(environment.ContentRootPath, Folder, file)).ReplaceLineEndings("\n").Trim();
        return Slot().Replace(text, slot =>
        {
            foreach (var (name, value) in values)
                if (name == slot.Groups[1].Value) return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            throw new InvalidOperationException($"{Folder}/{file}: {slot.Value} 자리에 넣을 값이 없습니다.");
        });
    }

    [GeneratedRegex(@"\{([A-Za-z]\w*)\}")]
    private static partial Regex Slot();
}
