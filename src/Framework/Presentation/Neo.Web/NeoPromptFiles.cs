using Neo.Core.Configuration;
using Neo.Core.Localization;

namespace Neo.Web;

/// <summary>고친 AI 지시문(설정 폴더의 prompts/)을 검사한다. 읽는 것은 Neo.Ai 의 AiPrompts 가 부를 때마다 한다.</summary>
internal sealed class NeoPromptFiles(string shipped, string edited)
{
    private Dictionary<string, string> _seen = [];

    public NeoSettings.Prepared Prepare()
    {
        var files = Directory.Exists(edited) ? Directory.GetFiles(edited).ToDictionary(f => Path.GetFileName(f)!, File.ReadAllText) : [];
        foreach (var (name, text) in files.ToList())
        {
            var original = Path.Combine(shipped, name);
            if (!File.Exists(original)) throw new InvalidOperationException($"prompts/{name}: 서버가 쓰지 않는 파일입니다");
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException($"prompts/{name}: 글이 없습니다");
            // 자리가 아닌 중괄호(JSON 의 모양)도 있으므로 {이름} 만 본다
            var before = File.ReadAllText(original);
            if (before == text) files.Remove(name);   // 고치지 않은 글
            if (NeoText.ExtraSlot(before, text) is { } extra) throw new InvalidOperationException($"prompts/{name}: {extra} 자리는 쓸 수 없습니다");
        }

        return new(files.Count != _seen.Count || files.Any(f => !_seen.TryGetValue(f.Key, out var old) || old != f.Value), () => _seen = files);
    }
}
