using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>스도쿠: 칸을 누르고 숫자를 누른다. 혼자 풀거나, 같은 문제를 여럿이 겨룬다.</summary>
public partial class SudokuView : RaceView
{
    private SudokuState _s = null!;
    private int _cell = -1;
    private bool _memo;
    private int _lock;

    protected override Rect2 Area => _s.Level < 0 ? default : new(-8, -8, 916, 924);

    private int Locked => Math.Max(0, (int)Math.Ceiling((_s.LockedUntil - Session.Now) / 1000));

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.SudokuState);
        if (first) return;
        if (before.Mistakes[You] != _s.Mistakes[You]) Sfx.Guess(false, true);
        else if (before.Filled[You] != _s.Filled[You]) Sfx.Tap();
    }

    /// <summary>다른 사람이 적어도 고른 칸은 그대로 둔다.</summary>
    protected override string Moment() => $"{_s.Level}/{Over}";

    protected override void Reset() => _cell = -1;

    /// <summary>바꿀 수 있는 칸: 비었거나 틀린 칸.</summary>
    private bool Open(int cell) => _s.Cells[cell] == 0 || _s.Wrong.Contains(cell);

    protected override void Build()
    {
        Board.QueueRedraw();
        if (_s.Level < 0)
        {
            PickLevel(_s.Leader, Texts.Get("sudoku.level_easy"), Texts.Get("sudoku.level_normal"), Texts.Get("sudoku.level_hard"));
            return;
        }

        People(i => Texts.Get("sudoku.progress", _s.Filled[i], _s.Blanks, _s.Mistakes[i]));
        Clock(_s.Level, _s.StartedAt, _s.Hints);
        _lock = Locked;
        if (!Over)
        {
            var can = Mine && _cell >= 0 && Open(_cell);
            var keys = Bottom.Add(new HBoxContainer());
            keys.AddThemeConstantOverride("separation", 6);
            for (var n = 1; n <= 9; n++)
            {
                var number = n;
                var left = Left(n);
                var usable = can && left > 0 && (_memo || _lock == 0);
                var key = Wide(keys, Face($"digit-{n}", new Vector2(0, 104), Colors.White,
                    usable ? () => Ui.Run(() => Send(_memo ? "note" : "place", ("cell", _cell), ("value", number))) : null, radius: 18));
                var box = Fill(key, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
                box.AddThemeConstantOverride("separation", -6);
                box.Add(Ui.Text(n.ToString(), 44, center: true, wrap: false));
                box.Add(Ui.Text(left.ToString(), 19, Ui.Soft, center: true, wrap: false));
                Quiet(key);
                if (!usable) key.Modulate = new Color(1, 1, 1, 0.5f);
            }

            var row = Bottom.Add(new HBoxContainer());
            Wide(row, Ui.Button(_memo ? Texts.Get("sudoku.memo_on") : Texts.Get("sudoku.memo_off"), () =>
            {
                _memo = !_memo;
                Redraw();
            }, plain: !_memo, size: 26));
            Wide(row, Ui.Button(Texts.Get("sudoku.erase"), () => Send("clear", ("cell", _cell)), plain: true, size: 26)).Disabled = !can;
            if (Solo) Wide(row, Ui.Button(Texts.Get("sudoku.hint"), () => Send("hint", ("cell", _cell)), plain: true, size: 26)).Disabled = !can;
        }

        Hint(Over ? _s.Ending ?? ""
            : _lock > 0 ? Texts.Get("sudoku.hint_resting", _lock)
            : _cell < 0 ? Texts.Get("sudoku.hint_choose_cell") : _memo ? Texts.Get("sudoku.hint_memo") : Texts.Get("sudoku.hint_choose_digit"), _lock > 0);
    }

    private int Left(int number) => 9 - Enumerable.Range(0, 81).Count(i => _s.Cells[i] == number && !_s.Wrong.Contains(i));

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_s is null || Over) return;
        if (_s.Level >= 0 && Locked != _lock) Redraw();
    }

    protected override void Auto()
    {
        if (_s.Level < 0)
        {
            Press("level-0");
            return;
        }

        if (Locked > 0) return;
        if (_cell >= 0 && Open(_cell))
        {
            var fits = Fits(_cell);
            Press(Solo && fits.Count != 1 ? Texts.Get("sudoku.hint") : $"digit-{(fits.Count > 0 ? fits[Random.Shared.Next(fits.Count)] : 1)}");
            return;
        }

        // 들어갈 수 있는 숫자가 가장 적은 칸부터
        var next = Enumerable.Range(0, 81).Where(Open).OrderBy(i => Fits(i).Count).ThenBy(_ => Random.Shared.Next()).First();
        TapBoard(new Vector2(next % 9, next / 9) * 100 + new Vector2(50, 50));
    }

    private List<int> Fits(int cell) => Enumerable.Range(1, 9)
        .Where(n => _s.Cells[cell] != n && !Enumerable.Range(0, 81).Any(i => i != cell && _s.Cells[i] == n && !_s.Wrong.Contains(i) && Related(i, cell))).ToList();

    private static bool Related(int a, int b) => a / 9 == b / 9 || a % 9 == b % 9 || (a / 27 == b / 27 && a % 9 / 3 == b % 9 / 3);

    protected override void Touch(Vector2 at)
    {
        if (at.X < 0 || at.Y < 0 || at.X >= 900 || at.Y >= 900) return;
        _cell = (int)at.Y / 100 * 9 + (int)at.X / 100;
        Redraw();
    }

    protected override void Paint()
    {
        Slab(new Color("7f6b93"), new Color("5d4b70"), 16);
        var picked = _cell < 0 ? 0 : _s.Cells[_cell];
        for (var cell = 0; cell < 81; cell++)
        {
            var (row, column) = (cell / 9, cell % 9);
            var at = new Vector2(column, row) * 100;
            var (value, given, wrong) = (_s.Cells[cell], _s.Puzzle[cell] != '0', _s.Wrong.Contains(cell));
            var answer = Over && Open(cell) ? _s.Answer?[cell] : null;
            var color = cell == _cell ? new Color("ffe08a")
                : wrong && answer is null ? new Color("ffd6dc")
                : picked > 0 && picked == value ? new Color("ffefb8")
                : _cell >= 0 && Related(cell, _cell) ? new Color("f3e9fb")
                : given ? new Color("fbf5ea") : Colors.White;
            // 3칸마다 굵은 줄이 남게 칸을 조금씩 줄인다
            var (left, top) = (column % 3 == 0 ? 4 : 1, row % 3 == 0 ? 4 : 1);
            var (right, bottom) = (column % 3 == 2 ? 4 : 1, row % 3 == 2 ? 4 : 1);
            Board.DrawRect(new Rect2(at.X + left, at.Y + top, 100 - left - right, 100 - top - bottom), color);
            var center = at + new Vector2(50, 50);
            if (answer is { } shown) Write(shown.ToString(), center, 60, Ui.Good);
            else if (value > 0) Write(value.ToString(), center, 60, given ? Ui.Ink : wrong ? Ui.Bad : new Color("2f6fd6"));
            else
            {
                for (var n = 1; n <= 9; n++)
                {
                    if (((_s.Notes[cell] >> n) & 1) == 1) Write(n.ToString(), at + new Vector2(20 + (n - 1) % 3 * 30, 20 + (n - 1) / 3 * 30), 27, Ui.Soft);
                }
            }
        }
    }
}
