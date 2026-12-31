using System;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>바둑: 자리를 누르면 돌을 놓아 보고, 한 번 더 누르면 둔다. 둘 다 쉬면 죽은 돌을 눌러 표시하고 집을 센다.</summary>
public partial class GoView : DuelView
{
    private const float Gap = 60;

    private GoState _s = null!;
    private int _ghost = -1;

    protected override Rect2 Area => _s.Phase == "size" ? default : new(-42, -42, (_s.Size - 1) * Gap + 84, (_s.Size - 1) * Gap + 92);

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.GoState);
        if (first) return;
        if (before.Captured.Sum() != _s.Captured.Sum()) Sfx.Coin();
        else if (before.Board != _s.Board) Sfx.Tap();
    }

    protected override string Moment() => $"{Mine}/{_s.Phase}/{_s.Turn}/{_s.Board}";

    protected override void Reset() => _ghost = -1;

    protected override void Build()
    {
        Board.QueueRedraw();
        if (_s.Phase == "size")
        {
            People(i => i == _s.Black ? Texts.Get("go.black") : Texts.Get("go.white"));
            Bottom.Add(Ui.Text(Texts.Get("go.size_hint"), 25, Ui.Soft, center: true));
            if (Mine)
            {
                var sizes = Bottom.Add(new HBoxContainer());
                foreach (var size in new[] { 9, 13, 19 }) Wide(sizes, Ui.Button(Texts.Get("go.lines", size), () => Send("size", ("size", size)))).SetMeta("id", $"size-{size}");
            }

            Hint(Mine ? Texts.Get("go.size_title") : WaitingFor());
            return;
        }

        People(i => Texts.Get("go.player_line", i == _s.Black ? Texts.Get("go.black") : Texts.Get("go.white"), _s.Captured[i == _s.Black ? 0 : 1]));
        if (_s.Score is { } score) Bottom.Add(Ui.Text(Texts.Get("go.area_line_komi", score[0], score[1], _s.Komi), 27, center: true));
        var counting = _s.Phase == "count";
        if (!Over)
        {
            var row = Bottom.Add(new HBoxContainer());
            if (counting)
            {
                Wide(row, Ui.Button(Texts.Get("go.agree"), () => Send("agree"), size: 26)).Disabled = _s.Agreed[You];
                Wide(row, Ui.Button(Texts.Get("go.resume"), () => Send("resume"), plain: true, size: 26));
            }
            else
            {
                if (_ghost >= 0) Wide(row, Ui.Button(Texts.Get("go.place_here"), () => Send("place", ("at", _ghost)), size: 26));
                Wide(row, Ui.Button(Texts.Get("go.pass"), () => Send("pass"), plain: true, size: 26)).Disabled = !Mine;
            }

            Quit(row);
        }

        Hint(Over ? _s.Ending ?? ""
            : counting ? _s.Agreed[You] ? Texts.Get("go.hint_waiting_agree") : Texts.Get("go.hint_mark_dead")
            : !Mine ? WaitingFor() : _ghost >= 0 ? Texts.Get("go.hint_tap_again") : Texts.Get("go.hint_choose"));
    }

    protected override void Auto()
    {
        if (_s.Phase == "size") Press("size-9");
        else if (_s.Phase == "count") Press(Texts.Get("go.agree"));
        else if (_ghost >= 0) TapBoard(Spot(_ghost));
        else
        {
            var free = Enumerable.Range(0, _s.Board.Length).Where(i => _s.Board[i] == '.' && i != _s.Ko).ToList();
            if (free.Count < 12 || Random.Shared.Next(60) == 0) Press(Texts.Get("go.pass"));
            else TapBoard(Spot(free[Random.Shared.Next(free.Count)]));
        }
    }

    protected override void Touch(Vector2 at)
    {
        var (x, y) = (Mathf.RoundToInt(at.X / Gap), Mathf.RoundToInt(at.Y / Gap));
        if (x < 0 || y < 0 || x >= _s.Size || y >= _s.Size) return;
        var cell = y * _s.Size + x;
        if (_s.Phase == "count")
        {
            if (_s.Board[cell] != '.') Ui.Run(() => Send("dead", ("at", cell)));
            return;
        }

        if (!Mine || _s.Board[cell] != '.') return;
        if (_ghost == cell)
        {
            Ui.Run(() => Send("place", ("at", cell)));
            return;
        }

        _ghost = cell;
        Sfx.Flip();
        Redraw();
    }

    private Vector2 Spot(int cell) => new Vector2(cell % _s.Size, cell / _s.Size) * Gap;

    protected override void Paint()
    {
        Slab(new Color("f1c67c"), new Color("c98f45"), 22);
        var line = new Color("8a5a26");
        var (size, end) = (_s.Size, (_s.Size - 1) * Gap);
        for (var i = 0; i < size; i++)
        {
            Board.DrawLine(new Vector2(0, i * Gap), new Vector2(end, i * Gap), line, 2.5f, true);
            Board.DrawLine(new Vector2(i * Gap, 0), new Vector2(i * Gap, end), line, 2.5f, true);
        }

        // 화점: 9줄은 다섯, 13 · 19줄은 가장자리에서 넷째 줄
        var edge = size == 9 ? 2 : 3;
        var lines = new[] { edge, (size - 1) / 2, size - 1 - edge };
        foreach (var r in lines)
        {
            foreach (var c in lines)
            {
                if (size == 19 || (r == lines[1]) == (c == lines[1])) Board.DrawCircle(new Vector2(c, r) * Gap, 6, line);
            }
        }

        for (var cell = 0; cell < _s.Board.Length; cell++)
        {
            var at = Spot(cell);
            var piece = _s.Board[cell];
            if (piece != '.') Picture(GameArt.Get("go-" + piece), at, 56, _s.Dead.Contains(cell) ? 0.4f : 1);
            if (_ghost == cell) Picture(GameArt.Get(You == _s.Black ? "go-b" : "go-w"), at, 56, 0.6f);
            if (_s.Phase == "play" && _s.Last.Count > 0 && _s.Last[0] == cell) Board.DrawCircle(at, 9, new Color(piece == 'b' ? "ffd95a" : "f2486b"));
            if (_s.Ko == cell && !Over) Board.DrawRect(new Rect2(at - new Vector2(12, 12), 24, 24), Ui.Accent, false, 4);
            if (_s.Territory?[cell] is 'b' or 'w')
            {
                Board.DrawStyleBox(Ui.Box(new Color(_s.Territory[cell] == 'b' ? "29233a" : "ffffff"), 4, 0, line, 2), new Rect2(at - new Vector2(10, 10), 20, 20));
            }
        }
    }
}
