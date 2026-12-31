using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>체스: 말을 누르면 갈 수 있는 칸이 보인다. 내 말이 늘 아래쪽이다.</summary>
public partial class ChessView : DuelView
{
    private static readonly (string Id, string Name, int Number)[] Promotions = { ("q", Texts.Get("chess.queen"), 5), ("r", Texts.Get("chess.rook"), 4), ("b", Texts.Get("chess.bishop"), 3), ("n", Texts.Get("chess.knight"), 2) };

    private ChessState _s = null!;
    private int _from = -1;
    private bool _promoting;

    protected override Rect2 Area => new(-14, -14, 828, 836);

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.ChessState);
        if (!first && before.Board != _s.Board) Sfx.Tap();
    }

    protected override string Moment() => $"{Mine}/{_s.Board}";

    protected override void Reset() => (_from, _promoting) = (-1, false);

    protected override void Build()
    {
        People(i => i == _s.White ? Texts.Get("chess.white") : Texts.Get("chess.black"));
        if (!Over) Quit(Bottom.Add(new HBoxContainer()), _s.Offer);
        var check = Mine && _s.Check >= 0;
        Hint(Over ? _s.Ending ?? "" : !Mine ? WaitingFor() : check ? Texts.Get("chess.hint_check") : _from < 0 ? Texts.Get("chess.hint_choose") : Texts.Get("chess.hint_target"), check);
        Board.QueueRedraw();
    }

    protected override void Auto()
    {
        if (_promoting) Press("promote-");
        else if (_s.Moves.Count > 0)
        {
            var choices = _from < 0 ? _s.Moves.Select(m => m[0]) : _s.Moves.Where(m => m[0] == _from).Select(m => m[1]);
            var all = choices.Distinct().ToList();
            TapBoard(Spot(all[Random.Shared.Next(all.Count)]) + new Vector2(50, 50));
        }
    }

    protected override void Touch(Vector2 at)
    {
        if (!Mine || at.X < 0 || at.Y < 0 || at.X >= 800 || at.Y >= 800) return;
        var (x, y) = ((int)at.X / 100, (int)at.Y / 100);
        var cell = _s.White == You ? (7 - y) * 8 + x : y * 8 + 7 - x;
        if (_s.Moves.Find(m => m[0] == _from && m[1] == cell) is { } move)
        {
            if (move[2] == 1) Promote(_from, cell);
            else Ui.Run(() => Send("move", ("from", _from), ("to", cell), ("promotion", 0)));
            return;
        }

        if (!_s.Moves.Exists(m => m[0] == cell)) return;
        _from = _from == cell ? -1 : cell;
        Sfx.Flip();
        Redraw();
    }

    private void Promote(int from, int to)
    {
        _promoting = true;
        var row = Ask(Texts.Get("chess.promote_title")).Add(new HBoxContainer());
        foreach (var (id, name, number) in Promotions)
        {
            var pick = Wide(row, Face("promote-" + id, new Vector2(0, 150), Colors.White, () => Ui.Run(() => Answer("move", ("from", from), ("to", to), ("promotion", number))), radius: 26));
            var box = Fill(pick, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
            box.Add(Ui.Picture(Piece(id, _s.White == You), 0, 90));
            box.Add(Ui.Text(name, 24, center: true, wrap: false));
            Quiet(pick);
        }
    }

    private static Texture2D Piece(string id, bool white) => GameArt.Get("chess-" + id, new Color(white ? "fff6e6" : "6b5a8e"));

    /// <summary>칸의 왼쪽 위.</summary>
    private Vector2 Spot(int cell)
    {
        var (x, y) = (cell % 8, 7 - cell / 8);
        return _s.White == You ? new Vector2(x, y) * 100 : new Vector2(7 - x, 7 - y) * 100;
    }

    protected override void Paint()
    {
        Slab(new Color("9187c9"), new Color("6f62a8"), 26);
        var targets = new HashSet<int>(_s.Moves.Where(m => m[0] == _from).Select(m => m[1]));
        for (var cell = 0; cell < 64; cell++)
        {
            var at = Spot(cell);
            var box = new Rect2(at, 100, 100);
            var center = at + new Vector2(50, 50);
            Board.DrawRect(box, new Color((cell / 8 + cell) % 2 == 0 ? "b3aae0" : "fbf6ff"));
            if (_s.Last.Contains(cell)) Board.DrawRect(box, new Color("ffd95a", 0.55f));
            if (_s.Check == cell) Board.DrawRect(box, new Color("ff5d6e", 0.65f));
            if (_from == cell) Board.DrawRect(box.Grow(-6), Pick, false, 8);
            var piece = _s.Board[cell];
            if (piece != '.') Picture(Piece(char.ToLowerInvariant(piece).ToString(), char.IsUpper(piece)), center - new Vector2(0, 2), 88);
            if (!targets.Contains(cell)) continue;
            if (piece == '.') Board.DrawCircle(center, 17, new Color(Can, 0.75f));
            else Ring(center, 43, Can, 9);
        }
    }
}
