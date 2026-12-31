using System.ComponentModel.DataAnnotations;

namespace Neo.Drop.Server;

/// <summary>업무 값 (rules.json).</summary>
public sealed class DropGameRules : IValidatableObject
{
    public DropPoints Points { get; init; } = new();
    public DropFall Fall { get; init; } = new();
    public RewardRules Reward { get; init; } = new();
    public CheckRules Check { get; init; } = new();

    /// <summary>보상: 지운 줄마다 · 점수 얼마마다 coin, 한 판 상한까지.</summary>
    public long RewardFor(long score, int lines) => Math.Min(Reward.MaxPerGame, lines * Reward.PerLine + score / Reward.ScorePerCoin);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Points.Lines.Length != 5 || Points.Lines.Any(p => p < 0)) yield return new("points.lines 는 0 이상의 수 다섯 개여야 합니다");
        if (Fall.FastestMs > Fall.SlowestMs) yield return new("fall.fastestMs 가 slowestMs 보다 큽니다");
    }

    public sealed class RewardRules
    {
        [Range(0, 1_000_000)] public long PerLine { get; init; }
        [Range(1, 1_000_000_000)] public long ScorePerCoin { get; init; } = 1;
        [Range(0, 1_000_000_000)] public long MaxPerGame { get; init; }
    }

    public sealed class CheckRules
    {
        [Range(0, 60_000)] public int MinMillisecondsPerPiece { get; init; }
    }
}

/// <summary>점수 규칙. 새 판을 시작할 때 화면에도 보낸다 — 화면과 서버가 같은 점수를 센다.</summary>
public sealed class DropPoints
{
    [Range(0, 1_000_000)] public long PerDroppedCell { get; init; }
    public long[] Lines { get; init; } = [];
    [Range(1, 1000)] public int LinesPerLevel { get; init; } = 1;
}

/// <summary>한 칸 떨어지는 시간 (화면이 쓴다).</summary>
public sealed class DropFall
{
    [Range(50, 10_000)] public int SlowestMs { get; init; }
    [Range(0, 10_000)] public int FasterPerLevelMs { get; init; }
    [Range(20, 10_000)] public int FastestMs { get; init; }
}
