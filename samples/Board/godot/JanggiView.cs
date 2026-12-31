using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>장기: 상차림을 고르고, 말을 누르면 갈 수 있는 자리가 보인다. 내 진영이 늘 아래쪽이다.</summary>
public partial class JanggiView : DuelView
{
    private static readonly string[] Setups = { "HEHE", "EHEH", "HEEH", "EHHE" };

    private JanggiState _s = null!;
    private int _from = -1;

    protected override Rect2 Area => new(-60, -60, 920, 1028);

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.JanggiState);
        if (!first && before.Board != _s.Board) Sfx.Tap();
    }

    protected override string Moment() => $"{Mine}/{_s.Phase}/{_s.Board}";

    protected override void Reset() => _from = -1;

    protected override void Build()
    {
        People(i => i == _s.Cho ? Texts.Get("janggi.cho_points", _s.Points[0]) : Texts.Get("janggi.han_points", _s.Points[1]));
        var choosing = _s.Phase != "play";
        if (Mine && choosing)
        {
            var orders = Bottom.Add(new HBoxContainer());
            foreach (var order in Setups)
            {
                var pick = Wide(orders, Ui.Button(string.Concat(order.Select(c => Letter(c))), () => Send("setup", ("order", order)), size: 26));
                pick.SetMeta("id", "setup-" + order);
            }
        }

        if (!Over)
        {
            var row = Bottom.Add(new HBoxContainer());
            if (!choosing) Wide(row, Ui.Button(Texts.Get("janggi.pass"), () => Send("pass"), plain: true, size: 26)).Disabled = !Mine || !_s.CanPass;
            Quit(row, _s.Offer);
        }

        var check = Mine && _s.Check >= 0;
        Hint(Over ? _s.Ending ?? "" : !Mine ? WaitingFor()
            : choosing ? Texts.Get("janggi.hint_setup")
            : check ? Texts.Get("janggi.hint_check")
            : _s.Facing ? Texts.Get("janggi.hint_facing")
            : _from < 0 ? Texts.Get("janggi.hint_choose") : Texts.Get("janggi.hint_target"), check);
        Board.QueueRedraw();
    }

    protected override void Auto()
    {
        if (_s.Phase != "play") Press("setup-");
        else if (_s.Moves.Count == 0) Press(Texts.Get("janggi.pass"));
        else
        {
            var choices = _from < 0 ? _s.Moves.Select(m => m[0]) : _s.Moves.Where(m => m[0] == _from).Select(m => m[1]);
            var all = choices.Distinct().ToList();
            TapBoard(Spot(all[Random.Shared.Next(all.Count)]));
        }
    }

    protected override void Touch(Vector2 at)
    {
        var (x, y) = (Mathf.RoundToInt(at.X / 100), Mathf.RoundToInt(at.Y / 100));
        if (!Mine || x is < 0 or > 8 || y is < 0 or > 9) return;
        var cell = _s.Cho == You ? y * 9 + x : (9 - y) * 9 + 8 - x;
        if (_s.Moves.Exists(m => m[0] == _from && m[1] == cell))
        {
            Ui.Run(() => Send("move", ("from", _from), ("to", cell)));
            return;
        }

        if (!_s.Moves.Exists(m => m[0] == cell)) return;
        _from = _from == cell ? -1 : cell;
        Sfx.Flip();
        Redraw();
    }

    private static string Letter(char piece) => piece switch
    {
        'K' => Texts.Get("janggi.cho"),
        'k' => Texts.Get("janggi.han"),
        'P' => Texts.Get("janggi.soldier_cho"),
        'p' => Texts.Get("janggi.soldier_han"),
        _ => char.ToUpperInvariant(piece) switch { 'G' => Texts.Get("janggi.guard"), 'R' => Texts.Get("janggi.chariot"), 'C' => Texts.Get("janggi.cannon"), 'H' => Texts.Get("janggi.horse"), _ => Texts.Get("janggi.elephant") },
    };

    private Vector2 Spot(int cell)
    {
        var (x, y) = (cell % 9, cell / 9);
        return _s.Cho == You ? new Vector2(x, y) * 100 : new Vector2(8 - x, 9 - y) * 100;
    }

    protected override void Paint()
    {
        Slab(new Color("f3c582"), new Color("c98344"), 30);
        var line = new Color("9a6430");
        void Line(float x, float y, float toX, float toY) => Board.DrawLine(new Vector2(x, y), new Vector2(toX, toY), line, 3.5f, true);
        for (var i = 0; i < 10; i++) Line(0, i * 100, 800, i * 100);
        for (var i = 0; i < 9; i++) Line(i * 100, 0, i * 100, 900);
        foreach (var top in new[] { 0, 700 })
        {
            Line(300, top, 500, top + 200);
            Line(500, top, 300, top + 200);
        }

        var targets = new HashSet<int>(_s.Moves.Where(m => m[0] == _from).Select(m => m[1]));
        for (var cell = 0; cell < 90; cell++)
        {
            var at = Spot(cell);
            var piece = _s.Board[cell];
            if (_s.Last.Contains(cell)) Board.DrawCircle(at, 52, new Color("ffe45a", 0.75f));
            if (_s.Check == cell) Board.DrawCircle(at, 58, new Color("ff5d6e", 0.75f));
            if (piece != '.')
            {
                // 궁과 차 · 포 · 마 · 상, 사 · 졸은 크기가 다르다
                var size = char.ToUpperInvariant(piece) switch { 'K' => 104, 'G' or 'P' => 76, _ => 92 };
                var color = new Color(char.IsUpper(piece) ? "14795d" : "cf2f48");
                Picture(GameArt.Get("janggi-piece", color), at, size);
                Write(Letter(piece), at - new Vector2(0, size * 0.04f), size / 2, color);
            }

            if (_from == cell) Ring(at, 50, Pick, 8);
            if (!targets.Contains(cell)) continue;
            if (piece == '.') Board.DrawCircle(at, 18, new Color(Can, 0.75f));
            else Ring(at, 50, Can, 9);
        }
    }
}
