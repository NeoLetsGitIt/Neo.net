using System;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>비밀 코드: 상대의 숨은 타일을 누르고 숫자를 고른다.</summary>
public partial class SecretCodeView : TableView
{
    private SecretCodeState _s = null!;
    private bool _guessed;

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.SecretCodeState);
        _guessed = !first && _s.LastGuess is not null && (before.LastGuess is null || !before.LastGuess.SequenceEqual(_s.LastGuess));
        if (_guessed) Sfx.Guess(_s.LastGuess![4] == 1, _s.LastGuess[0] == You);
        else if (!first && before.Rows.Sum(r => r.Count) != _s.Rows.Sum(r => r.Count)) Sfx.Tap();
    }

    protected override string Moment() => $"{Mine}/{_s.Phase}/{_s.Turn}";

    protected override void Build()
    {
        for (var i = 1; i < Room.Players.Count; i++) Row(Middle, (You + i) % Room.Players.Count);

        if (_s.LastGuess is { } g)
        {
            var right = g[4] == 1;
            Middle.Add(Ui.Text($"{Who(g[0])}: {Who(g[1])}의 {g[2] + 1}번째는 {Number(g[3])}? {(right ? "정답!" : "틀렸습니다")}", 25, right ? Ui.Gold : new Color("ffb39e"), center: true));
        }

        var drawing = Mine && _s.Phase == "draw";
        var pools = Bottom.Add(new HBoxContainer());
        foreach (var (black, count) in new[] { (true, _s.PoolBlack), (false, _s.PoolWhite) })
        {
            var can = drawing && count > 0;
            var pool = pools.Add(Face(black ? "pool-black" : "pool-white", new Vector2(0, 96), new Color(black ? "23272e" : "fdfdf8"),
                can ? () => Ui.Run(() => Send("draw", ("black", black))) : null, can ? Ui.Gold : new Color("99aaaa"), 14, can ? 5 : 2));
            pool.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Fill(pool, Ui.Text($"{(black ? "검은" : "흰")} 타일 {count}", 26, black ? Ui.Paper : Ui.Ink, center: true));
            if (!drawing) pool.Modulate = new Color(1, 1, 1, 0.6f);
        }

        Row(Bottom, You);
        if (Mine && _s.Phase == "more") Bottom.Add(Ui.Button("여기서 멈추기", () => Send("stop")));
        Hint(!Mine ? WaitingFor() : _s.Phase switch
        {
            "setup" => "조커를 놓을 자리를 고르세요",
            "place" => "뽑은 조커를 놓을 자리를 고르세요",
            "draw" => "뽑을 타일 색을 고르세요",
            "guess" => "상대의 숨은 타일을 골라 숫자를 맞혀 보세요",
            "more" => "정답! 더 추리하거나 멈추세요",
            _ => "틀렸습니다. 공개할 내 타일을 고르세요",
        }, Mine && _s.Phase == "penalty");
    }

    protected override void Auto()
    {
        if (Press("pool-") || Press("gap-") || Press("own-") || Press("number-")) return;
        if (_s.Phase == "more" && Random.Shared.Next(2) == 0) Press("여기서 멈추기");
        else Press("tile-");
    }

    private static string Number(int number) => number < 0 ? "조커" : number.ToString();

    private void Row(VBoxContainer parent, int seat)
    {
        var mine = seat == You;
        var now = !Over && Play.Waiting.Contains(seat);
        var panel = parent.Add(Panel(Ui.FeltLight, 14, 12, now ? Ui.Gold : Ui.FeltLight, 3));
        var box = panel.Add(new VBoxContainer());
        box.AddThemeConstantOverride("separation", 8);
        var gone = _s.Rows[seat].All(t => t.Open) ? " · 탈락" : _s.LooseCounts[seat] > 0 ? " · 조커 놓는 중" : "";
        box.Add(Ui.Text(Who(seat) + (mine ? " (나)" : "") + gone, 24, Ui.Seat(seat).Lightened(0.45f)));
        var tiles = box.Add(Flow(8));
        var width = _s.Rows[seat].Count switch { <= 8 => 72, 9 => 63, _ => 56 };
        var placing = mine && Mine && _s.Phase is "setup" or "place" && _s.Loose.Count > 0;
        if (placing) Gap(tiles, 0);
        for (var i = 0; i < _s.Rows[seat].Count; i++)
        {
            var (index, tile) = (i, _s.Rows[seat][i]);
            Action? pick = !Mine || tile.Open ? null
                : mine ? _s.Phase == "penalty" ? () => Ui.Run(() => Send("reveal", ("index", index))) : null
                : _s.Phase is "guess" or "more" ? () => Guess(seat, index) : null;
            var hit = _s.LastGuess is { } g && g[1] == seat && g[2] == index;
            var face = tiles.Add(Face(mine ? $"own-{index}" : $"tile-{seat}-{index}", new Vector2(width, 104), new Color(tile.Black ? "23272e" : "fdfdf8"), pick,
                pick is not null ? Ui.Gold : hit ? Ui.Accent : tile.Fresh ? new Color("6fc3f7") : new Color("99aaaa"), 10, pick is not null || hit || tile.Fresh ? 4 : 1));
            var text = tile.Number is not { } n ? "?" : n < 0 ? "-" : n.ToString();
            Fill(face, Ui.Text(text, 42, tile.Black ? Ui.Paper : Ui.Ink, center: true, wrap: false));
            if (tile.Open)
            {
                // 공개된 타일은 눕혀 놓은 것처럼: 아래에 붉은 줄
                var line = Fill(face, new ColorRect { Color = Ui.Accent });
                line.AnchorTop = 1;
                (line.OffsetLeft, line.OffsetRight, line.OffsetTop, line.OffsetBottom) = (10, -10, -16, -10);
            }

            if (_guessed && hit) Pop(face, 1.4f);
            if (placing) Gap(tiles, index + 1);
        }
    }

    private void Gap(HFlowContainer tiles, int index)
    {
        var gap = tiles.Add(Face($"gap-{index}", new Vector2(44, 104), new Color(Ui.Gold, 0.35f), () => Ui.Run(() => Send("place", ("index", index))), Ui.Gold, 10, 2));
        Fill(gap, Ui.Text("+", 34, center: true, wrap: false));
    }

    private void Guess(int seat, int index)
    {
        var grid = Ask($"{Who(seat)}의 {index + 1}번째 타일은?").Add(new GridContainer { Columns = 4 });
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 12);
        for (var n = 0; n <= 12; n++)
        {
            var number = n == 12 ? -1 : n;
            var pick = grid.Add(Face($"number-{number}", new Vector2(0, 104), Ui.FeltLight, () => Ui.Run(() => Answer("guess", ("seat", seat), ("index", index), ("number", number)))));
            pick.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Fill(pick, Ui.Text(Number(number), number < 0 ? 28 : 40, center: true, wrap: false));
        }
    }
}
