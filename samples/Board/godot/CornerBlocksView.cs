using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;

namespace NeoBoard;

/// <summary>모퉁이 블록: 아래에서 조각을 고르고 판을 누르면 놓을 수 있는 자리에 맞춰 보인다. 돌리고 뒤집은 뒤 놓는다.</summary>
public partial class CornerBlocksView : DuelView
{
    private CornerBlocksState _s = null!;
    private int _piece = -1;
    private int _turns;
    private bool _flip;
    private int _at = -1;
    private int _tries;
    private (List<int> Cells, bool Ok)? _ghost;

    protected override Rect2 Area => new(-6, -6, _s.Size * 40 + 12, _s.Size * 40 + 20);

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.CornerBlocksState);
        if (!first && before.Last.Count + before.Turn * 100 + before.Scores.Sum() * 1000 != _s.Last.Count + _s.Turn * 100 + _s.Scores.Sum() * 1000) Sfx.Tap();
    }

    protected override string Moment() => $"{Mine}/{_s.Left[You].Count}";

    /// <summary>고른 조각은 차례를 기다리는 동안에도 남겨 둔다.</summary>
    protected override void Reset()
    {
        _at = -1;
        _tries = 0;
        if (!_s.Left[You].Contains(_piece)) _piece = -1;
    }

    private static List<Vector2I> Turned(List<List<int>> piece, int turns, bool flip)
    {
        var cells = piece.Select(c => new Vector2I(flip ? -c[0] : c[0], c[1])).ToList();
        for (var i = 0; i < turns; i++) cells = cells.Select(c => new Vector2I(-c.Y, c.X)).ToList();
        var corner = new Vector2I(cells.Min(c => c.X), cells.Min(c => c.Y));
        return cells.Select(c => c - corner).ToList();
    }

    private bool Allowed(List<int> cells)
    {
        bool MineAt(int x, int y) => x >= 0 && y >= 0 && x < _s.Size && y < _s.Size && _s.Board[y * _s.Size + x] == You + 1;
        return cells.Any(_s.Corners.Contains) && cells.All(c =>
        {
            var (x, y) = (c % _s.Size, c / _s.Size);
            return _s.Board[c] == 0 && !MineAt(x - 1, y) && !MineAt(x + 1, y) && !MineAt(x, y - 1) && !MineAt(x, y + 1);
        });
    }

    /// <summary>누른 칸을 조각의 어느 칸으로든 덮어 본다: 놓을 수 있는 자리가 있으면 그것, 없으면 가운데 맞춘 자리.</summary>
    private (List<int> Cells, bool Ok)? Snap()
    {
        if (_piece < 0 || _at < 0) return null;
        var shape = Turned(_s.Pieces[_piece], _turns, _flip);
        var at = new Vector2I(_at % _s.Size, _at / _s.Size);
        var far = new Vector2I(shape.Max(c => c.X), shape.Max(c => c.Y));
        var most = Vector2I.One * (_s.Size - 1) - far;
        List<int> Put(Vector2I corner) => shape.Select(c => (corner.Y + c.Y) * _s.Size + corner.X + c.X).ToList();
        foreach (var hold in shape)
        {
            var corner = at - hold;
            if (corner.X < 0 || corner.Y < 0 || corner.X > most.X || corner.Y > most.Y) continue;
            if (Put(corner) is var cells && Allowed(cells)) return (cells, true);
        }

        return (Put((at - far / 2).Clamp(Vector2I.Zero, most)), false);
    }

    protected override void Build()
    {
        _ghost = Mine ? Snap() : null;
        Board.QueueRedraw();
        People(i => Texts.Get("corner_blocks.cells_and", _s.Scores[i], _s.Done[i] ? Texts.Get("corner_blocks.end") : Texts.Get("corner_blocks.piece", _s.Left[i].Count)));
        if (Over)
        {
            Hint("");
            return;
        }

        Hint(_s.Done[You] ? Texts.Get("corner_blocks.hint_stuck")
            : !Mine ? WaitingFor()
            : _piece < 0 ? Texts.Get("corner_blocks.hint_choose")
            : _at < 0 ? _s.First ? Texts.Get("corner_blocks.hint_start") : Texts.Get("corner_blocks.hint_corner")
            : _ghost is { Ok: true } ? Texts.Get("corner_blocks.hint_ok") : Texts.Get("corner_blocks.hint_bad_native"), _ghost is { Ok: false });
        if (Mine)
        {
            var row = Row();
            Wide(row, Ui.Button(Texts.Get("corner_blocks.rotate"), () => Turn(1, false), plain: true, size: 26)).Disabled = _piece < 0;
            Wide(row, Ui.Button(Texts.Get("corner_blocks.flip"), () => Turn(0, true), plain: true, size: 26)).Disabled = _piece < 0;
            Wide(row, Ui.Button(Texts.Get("corner_blocks.place"), () => Send("place", ("cells", new JsonArray(_ghost!.Value.Cells.Select(c => (JsonNode)c).ToArray()))), size: 28)).Disabled = _ghost is not { Ok: true };
        }

        var tray = Bottom.Add(new GridContainer { Columns = 7 });
        tray.AddThemeConstantOverride("h_separation", 6);
        tray.AddThemeConstantOverride("v_separation", 8);
        foreach (var id in Enumerable.Reverse(_s.Left[You]))
        {
            var piece = id;
            var usable = !Mine || _s.Playable.Contains(id);
            var button = Wide(tray, Face($"piece-{id}", new Vector2(0, 84), id == _piece ? Ui.Sun : Colors.White, usable ? () => Choose(piece) : null, id == _piece ? Ui.Gold : null, 14));
            if (!usable) button.Modulate = new Color(1, 1, 1, 0.35f);
            var cells = Turned(_s.Pieces[id], id == _piece ? _turns : 0, id == _piece && _flip);
            button.Draw += () =>
            {
                var size = Math.Min(button.Size.X, button.Size.Y) / 5.6f;
                var from = button.Size / 2 - new Vector2(cells.Max(c => c.X) + 1, cells.Max(c => c.Y) + 1) * size / 2;
                foreach (var cell in cells) button.DrawTextureRect(GameArt.Get("block", Ui.Seat(You), 80), new Rect2(from + (Vector2)cell * size, Vector2.One * size), false);
            };
        }
    }

    private void Choose(int piece)
    {
        if (piece != _piece) (_turns, _flip) = (0, false);
        _piece = piece;
        Redraw();
    }

    private void Turn(int by, bool flip)
    {
        _turns = (_turns + by) % 4;
        _flip ^= flip;
        Redraw();
    }

    protected override void Touch(Vector2 at)
    {
        var limit = _s.Size * 40;
        if (!Mine || _piece < 0 || at.X < 0 || at.Y < 0 || at.X >= limit || at.Y >= limit) return;
        _at = (int)at.Y / 40 * _s.Size + (int)at.X / 40;
        Redraw();
    }

    protected override void Auto()
    {
        if (_ghost is { Ok: true })
        {
            Press(Texts.Get("corner_blocks.place"));
            return;
        }

        // 조각마다 몇 번 돌려 보고 안 되면 다른 조각으로
        if (_piece < 0 || !_s.Playable.Contains(_piece) || ++_tries % 9 == 0)
        {
            Press($"piece-{_s.Playable[Random.Shared.Next(_s.Playable.Count)]}");
            return;
        }

        if (_at >= 0 && _tries % 3 > 0)
        {
            Press(_tries % 9 == 5 ? Texts.Get("corner_blocks.flip") : Texts.Get("corner_blocks.rotate"));
            return;
        }

        var spot = _s.Corners[Random.Shared.Next(_s.Corners.Count)];
        TapBoard(new Vector2(spot % _s.Size, spot / _s.Size) * 40 + new Vector2(20, 20));
    }

    protected override void Paint()
    {
        Slab(new Color("b9a6cf"), new Color("9580b0"), 14);
        var empty = Ui.Box(new Color("f4edfa"), 6);
        for (var cell = 0; cell < _s.Board.Count; cell++)
        {
            var at = new Vector2(cell % _s.Size, cell / _s.Size) * 40;
            if (_s.Board[cell] > 0)
            {
                Board.DrawTextureRect(GameArt.Get("block", Ui.Seat(_s.Board[cell] - 1), 80), new Rect2(at, 40, 40), false);
                continue;
            }

            Board.DrawStyleBox(empty, new Rect2(at + Vector2.One, 38, 38));
            var start = _s.Starts.IndexOf(cell);
            if (start >= 0) Board.DrawCircle(at + new Vector2(20, 20), 12, new Color(Ui.Seat(start), 0.55f));
            if (_s.Corners.Contains(cell)) Board.DrawCircle(at + new Vector2(20, 20), 6, Ui.Seat(You));
        }

        foreach (var cell in _s.Last) Board.DrawCircle(new Vector2(cell % _s.Size, cell / _s.Size) * 40 + new Vector2(20, 20), 5, Colors.White);
        if (_ghost is not { } ghost) return;
        foreach (var cell in ghost.Cells)
        {
            var at = new Vector2(cell % _s.Size, cell / _s.Size) * 40;
            Board.DrawTextureRect(GameArt.Get("block", Ui.Seat(You), 80), new Rect2(at, 40, 40), false, new Color(1, 1, 1, ghost.Ok ? 0.9f : 0.5f));
            Board.DrawRect(new Rect2(at + new Vector2(2, 2), 36, 36), ghost.Ok ? Colors.White : Ui.Ink, false, 4);
        }
    }
}
