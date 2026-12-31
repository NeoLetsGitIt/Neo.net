#if (useSample)
using System.ComponentModel.DataAnnotations;

#endif
namespace Neo.Starter.Web;

/// <summary>업무 값 (rules.json). 필요한 곳에서 주입받는다. 값의 범위를 여기에 적으면 시작할 때 검사한다.</summary>
public sealed class StarterRules
{
#if (useSample)
    public ItemRules Items { get; init; } = new();

    public sealed class ItemRules
    {
        [Range(1, 200)] public int PageSize { get; init; } = 20;
    }
#endif
}
