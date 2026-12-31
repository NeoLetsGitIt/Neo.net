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
            Middle.Add(Ui.Text(Texts.Get("secret_code.guess_line", Who(g[0]), Who(g[1]), g[2] + 1, Number(g[3]), right ? Texts.Get("secret_code.right") : Texts.Get("secret_code.wrong_result")), 25, right ? Ui.Good : Ui.Bad, center: true));
        }

        var drawing = Mine && _s.Phase == "draw";
        var pools = Bottom.Add(new HBoxContainer());
        foreach (var (black, count) in new[] { (true, _s.PoolBlack), (false, _s.PoolWhite) })
        {
            var can = drawing && count > 0;
            var pool = pools.Add(Face(black ? "pool-black" : "pool-white", new Vector2(0, 104), can ? Ui.Sun : Colors.White,
                can ? () => Ui.Run(() => Send("draw", ("black", black))) : null, can ? Ui.Gold : null, 28, 5));
            pool.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var inside = Fill(pool, new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
            inside.Add(Ui.Picture(GameArt.Get(black ? "code-black" : "code-white"), 58, 84));
            inside.Add(Ui.Text(Texts.Get("secret_code.tile_label", black ? Texts.Get("secret_code.black") : Texts.Get("secret_code.white"), count), 26, wrap: false));
            Quiet(pool);
            if (!drawing) pool.Modulate = new Color(1, 1, 1, 0.75f);
        }

        Row(Bottom, You);
        if (Mine && _s.Phase == "more") Bottom.Add(Ui.Button(Texts.Get("secret_code.stop"), () => Send("stop")));
        Hint(!Mine ? WaitingFor() : _s.Phase switch
        {
            "setup" => Texts.Get("secret_code.hint_place_joker"),
            "place" => Texts.Get("secret_code.hint_place_drawn"),
            "draw" => Texts.Get("secret_code.hint_draw"),
            "guess" => Texts.Get("secret_code.hint_guess"),
            "more" => Texts.Get("secret_code.hint_more"),
            _ => Texts.Get("secret_code.hint_reveal"),
        }, Mine && _s.Phase == "penalty");
    }

    protected override void Auto()
    {
        if (Press("pool-") || Press("gap-") || Press("own-") || Press("number-")) return;
        if (_s.Phase == "more" && Random.Shared.Next(2) == 0) Press(Texts.Get("secret_code.stop"));
        else Press("tile-");
    }

    private static string Number(int number) => number < 0 ? Texts.Get("secret_code.joker") : number.ToString();

    private void Row(VBoxContainer parent, int seat)
    {
        var mine = seat == You;
        var now = !Over && Play.Waiting.Contains(seat);
        var panel = parent.Add(Panel(now ? Ui.Sun : Ui.Lilac, 28, 14, now ? Ui.Gold : Ui.Lilac, 3));
        var box = panel.Add(new VBoxContainer());
        box.AddThemeConstantOverride("separation", 8);
        var gone = _s.Rows[seat].All(t => t.Open) ? Texts.Get("secret_code.out_tag") : _s.LooseCounts[seat] > 0 ? Texts.Get("secret_code.placing_joker_tag") : "";
        var head = box.Add(new HBoxContainer());
        var avatar = head.Add(Ui.Avatar(seat, gone == Texts.Get("secret_code.out_tag") ? "sleep" : _s.LastGuess is { } last && last[0] == seat ? last[4] == 1 ? "happy" : "sad" : "idle", 48));
        if (now) Hop(avatar);
        head.Add(Ui.Text((mine ? Texts.Get("common.me") : Who(seat)) + gone, 24));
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
            var face = tiles.Add(Face(mine ? $"own-{index}" : $"tile-{seat}-{index}", new Vector2(width, 104), Colors.Transparent, pick,
                pick is not null ? Ui.Gold : hit ? Ui.Accent : tile.Fresh ? new Color("3d9be8") : null, 18, 4));
            Fill(face, Ui.Picture(GameArt.Get($"code-{(tile.Black ? "black" : "white")}{(tile.Open ? "-open" : "")}"), 0, 0), 3);
            var text = tile.Number is not { } n ? "?" : n < 0 ? "-" : n.ToString();
            Fill(face, Ui.Text(text, 40, tile.Black ? Colors.White : Ui.Ink, center: true, wrap: false)).OffsetTop = 38;
            if (tile.Open) face.Modulate = new Color(1, 1, 1, 0.6f); // 공개된 타일은 흐리게

            if (_guessed && hit) Pop(face, 1.4f);
            if (placing) Gap(tiles, index + 1);
        }
    }

    private void Gap(HFlowContainer tiles, int index)
    {
        var gap = tiles.Add(Face($"gap-{index}", new Vector2(44, 104), Colors.White, () => Ui.Run(() => Send("place", ("index", index))), Ui.Accent, 16, 4));
        Fill(gap, Ui.Text("+", 34, Ui.Accent, center: true, wrap: false));
    }

    private void Guess(int seat, int index)
    {
        var grid = Ask(Texts.Get("secret_code.guess_title", Who(seat), index + 1)).Add(new GridContainer { Columns = 4 });
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 16);
        for (var n = 0; n <= 12; n++)
        {
            var number = n == 12 ? -1 : n;
            var pick = grid.Add(Face($"number-{number}", new Vector2(0, 104), Colors.White, () => Ui.Run(() => Answer("guess", ("seat", seat), ("index", index), ("number", number))), radius: 26));
            pick.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Fill(pick, Ui.Text(Number(number), number < 0 ? 28 : 40, center: true, wrap: false));
        }
    }
}
