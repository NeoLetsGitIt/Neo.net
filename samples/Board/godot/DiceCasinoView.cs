using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>주사위 카지노: 굴리면 주사위가 구르다 멈추고, 놓을 카지노를 누른다.</summary>
public partial class DiceCasinoView : TableView
{
    private const double RollSeconds = 0.6;

    private static readonly string[] BillColors = { "", "5b9c87", "4d86c9", "8f68cc", "d9606f", "c98a18", "3a9c58", "23929c", "c2559f", "db6a24" };
    private static readonly string[] Keepers = { "chick", "bear", "pig", "frog", "penguin", "rabbit" };

    private readonly List<TextureRect> _rolling = new();
    private DiceCasinoState _s = null!;
    private double _rollUntil;

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.DiceCasinoState);
        if (first) return;
        if (_s.Rolled is not null && (before.Rolled is null || before.Turn != _s.Turn))
        {
            _rollUntil = Session.Now + RollSeconds * 1000;
            Sfx.Dice(_s.Turn == You);
        }
        else if (_s.Round != before.Round || play.Result is not null) Sfx.Coin();
        else if (_s.Dice.Sum(d => d.Sum()) != before.Dice.Sum(d => d.Sum())) Sfx.Tap();
    }

    protected override void Build()
    {
        Top.Add(Ui.Text(Texts.Get("dice_casino.round", _s.Round, _s.Rounds), 28, Ui.Bad, center: true));
        People(i => Texts.Get("dice_casino.money_and_dice", _s.Money[i], _s.Left[i]));

        Middle.Add(new Control { CustomMinimumSize = new Vector2(0, 2) }); // 첫 줄 차양이 잘리지 않게
        var grid = Middle.Add(new GridContainer { Columns = 2, SizeFlagsVertical = SizeFlags.ExpandFill });
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 18);
        for (var c = 0; c < 6; c++)
        {
            var value = c + 1;
            var can = Mine && _s.Rolled?.Contains(value) == true;
            var casino = grid.Add(Face($"casino-{value}", new Vector2(0, 176), can ? Ui.Sun : Colors.White,
                can ? () => Ui.Run(() => Send("place", ("value", value))) : null, can ? Ui.Gold : null, 26, 6));
            casino.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            casino.SizeFlagsVertical = SizeFlags.ExpandFill;
            var awning = Fill(casino, Ui.Picture(GameArt.Get($"awning-{value}", pixels: 640), 0, 0));
            awning.StretchMode = TextureRect.StretchModeEnum.Scale;
            (awning.AnchorBottom, awning.OffsetLeft, awning.OffsetRight, awning.OffsetTop, awning.OffsetBottom) = (0, -4, 4, -8, 38);
            var row = Fill(casino, new HBoxContainer(), 10);
            row.OffsetTop = 40;
            var sign = row.Add(new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
            sign.AddThemeConstantOverride("separation", -4);
            sign.Add(Ui.Picture(GameArt.Get($"{Keepers[c]}-{(can ? "happy" : "idle")}"), 64, 58));
            sign.Add(Ui.Picture(GameArt.Get($"die-{value}-white"), 56, 56));
            var box = row.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center });
            box.AddThemeConstantOverride("separation", 8);
            var bills = box.Add(Flow(6));
            foreach (var bill in _s.Casinos[c])
            {
                bills.Add(Panel(new Color(BillColors[Math.Clamp(bill, 1, 9)]), 14, 10, new Color(Colors.White, 0.6f), 3)).Add(Ui.Text(Texts.Get("dice_casino.money", bill), 23, Colors.White, wrap: false));
            }

            var bets = box.Add(Flow(8));
            for (var seat = 0; seat < _s.Dice[c].Count; seat++)
            {
                if (_s.Dice[c][seat] == 0) continue;
                var bet = bets.Add(new HBoxContainer());
                bet.AddThemeConstantOverride("separation", 4);
                bet.Add(Ui.Picture(Die(value, seat), 40, 40));
                bet.Add(Ui.Text($"×{_s.Dice[c][seat]}", 24, wrap: false));
            }

            Quiet(casino);
        }

        if (_s.Paid.Count > 0)
        {
            Middle.Add(Ui.Text(Texts.Get("dice_casino.last_round", string.Join(" · ", _s.Paid.Select(p => Texts.Get("dice_casino.payout_line", p[0], Who(p[1]), p[2])))), 21, Ui.Soft, center: true));
        }

        _rolling.Clear();
        var dice = Bottom.Add(Flow(10));
        dice.CustomMinimumSize = new Vector2(0, 76);
        foreach (var value in _s.Rolled ?? new List<int>())
        {
            var die = dice.Add(Ui.Picture(Die(value, _s.Turn), 76, 76));
            die.PivotOffset = new Vector2(38, 38);
            _rolling.Add(die);
        }

        if (Mine && _s.Rolled is null) Bottom.Add(Ui.Button(Texts.Get("dice_casino.roll", _s.Left[You]), () => Send("roll"), size: 34)).CustomMinimumSize = new Vector2(0, 120);
        Hint(!Mine ? WaitingFor() : _s.Rolled is null ? Texts.Get("dice_casino.my_turn") : Texts.Get("dice_casino.hint_choose_native"));
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_rollUntil == 0 || _s.Rolled is null) return;
        var rolling = Session.Now < _rollUntil;
        for (var i = 0; i < _rolling.Count && i < _s.Rolled.Count; i++)
        {
            if (rolling && Random.Shared.NextDouble() > delta * 14) continue;
            _rolling[i].Texture = Die(rolling ? Random.Shared.Next(1, 7) : _s.Rolled[i], _s.Turn);
            _rolling[i].Rotation = rolling ? (float)Random.Shared.NextDouble() * 1.2f - 0.6f : 0;
        }

        if (!rolling) _rollUntil = 0;
    }

    protected override void Auto()
    {
        if (!Press(Texts.Get("common.die"))) Press("casino-");
    }

    private static Texture2D Die(int value, int seat) => GameArt.Get($"die-{value}", Ui.Seat(seat));
}
