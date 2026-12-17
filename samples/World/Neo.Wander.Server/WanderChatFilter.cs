using Microsoft.Extensions.Options;
using Neo.World.Chat;

namespace Neo.Wander.Server;

/// <summary>샘플 금칙어 설정 (<c>Wander:Chat</c>).</summary>
public sealed class WanderChatOptions
{
    /// <summary>별표로 가릴 낱말 (대소문자 무시).</summary>
    public List<string> MaskedWords { get; set; } = [];

    /// <summary>들어 있으면 채팅 자체를 막을 낱말 (Blocked 로 거절).</summary>
    public List<string> BlockedWords { get; set; } = [];
}

/// <summary>
/// 샘플 채팅 필터: 가릴 낱말은 같은 길이의 별표로, 막을 낱말이 있으면 거절한다.
/// I/O 스레드에서 불리므로 메모리의 목록만 본다 (실서비스는 금칙어 서비스 목록을 주기적으로 받아 두는 식).
/// </summary>
public sealed class WanderChatFilter(IOptions<WanderChatOptions> options) : IChatFilter
{
    private readonly WanderChatOptions _options = options.Value;

    public string? Filter(in ChatFilterContext context)
    {
        var text = context.Text;
        foreach (var word in _options.BlockedWords)
        {
            if (text.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        foreach (var word in _options.MaskedWords)
        {
            text = text.Replace(word, new string('*', word.Length), StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }
}
