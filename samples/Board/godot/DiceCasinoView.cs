using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>주사위 카지노: 굴리면 주사위가 구르다 멈추고, 놓을 카지노를 누른다.</summary>
public partial class DiceCasinoView : TableView
{
    private const double RollSeconds = 0.6;

    private static readonly string[] BillColors = { "", "#5f7d71", "#5b7da3", "#83699f", "#a86a6a", "#a37d32", "#4a8d58", "#3f8199", "#94598f", "#b06a2c" };
    private static readonly Color Bright = new("fbf6ea");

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
        Top.Add(Ui.Text($"{_s.Round} / {_s.Rounds} 라운드", 26, Ui.Gold, center: true));
        People(i => $"{_s.Money[i]}만 · 주사위 {_s.Left[i]}");

        var grid = Middle.Add(new GridContainer { Columns = 2, SizeFlagsVertical = SizeFlags.ExpandFill });
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 12);
        for (var c = 0; c < 6; c++)
        {
            var value = c + 1;
            var can = Mine && _s.Rolled?.Contains(value) == true;
            var casino = grid.Add(Face($"casino-{value}", new Vector2(0, 170), can ? new Color("2f7a64") : Ui.FeltLight,
                can ? () => Ui.Run(() => Send("place", ("value", value))) : null, can ? Ui.Gold : null, 16));
            casino.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            casino.SizeFlagsVertical = SizeFlags.ExpandFill;
            var row = Fill(casino, new HBoxContainer(), 10);
            row.Add(Ui.Picture(Die(value, "#fbf6ea", "#2b2a26"), 58, 58));
            var box = row.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center });
            box.AddThemeConstantOverride("separation", 8);
            var bills = box.Add(Flow(6));
            foreach (var bill in _s.Casinos[c])
            {
                bills.Add(Panel(new Color(BillColors[Math.Clamp(bill, 1, 9)]), 6, 10)).Add(Ui.Text($"{bill}만", 22, Bright, wrap: false));
            }

            var bets = box.Add(Flow(8));
            for (var seat = 0; seat < _s.Dice[c].Count; seat++)
            {
                if (_s.Dice[c][seat] == 0) continue;
                var bet = bets.Add(new HBoxContainer());
                bet.AddThemeConstantOverride("separation", 4);
                bet.Add(Ui.Picture(Die(value, Hex(seat), "#ffffff"), 36, 36));
                bet.Add(Ui.Text($"×{_s.Dice[c][seat]}", 24, wrap: false));
            }

            Quiet(casino);
        }

        if (_s.Paid.Count > 0)
        {
            Middle.Add(Ui.Text("지난 라운드: " + string.Join(" · ", _s.Paid.Select(p => $"{p[0]}번 {Who(p[1])} +{p[2]}만")), 21, Ui.Soft, center: true));
        }

        _rolling.Clear();
        var dice = Bottom.Add(Flow(10));
        dice.CustomMinimumSize = new Vector2(0, 76);
        foreach (var value in _s.Rolled ?? new List<int>())
        {
            var die = dice.Add(Ui.Picture(Die(value, Hex(_s.Turn), "#ffffff"), 72, 72));
            die.PivotOffset = new Vector2(36, 36);
            _rolling.Add(die);
        }

        if (Mine && _s.Rolled is null) Bottom.Add(Ui.Button($"주사위 {_s.Left[You]}개 굴리기", () => Send("roll"), size: 34)).CustomMinimumSize = new Vector2(0, 120);
        Hint(!Mine ? WaitingFor() : _s.Rolled is null ? "내 차례입니다" : "놓을 카지노를 고르세요. 그 눈의 주사위가 모두 갑니다.");
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_rollUntil == 0 || _s.Rolled is null) return;
        var rolling = Session.Now < _rollUntil;
        for (var i = 0; i < _rolling.Count && i < _s.Rolled.Count; i++)
        {
            if (rolling && Random.Shared.NextDouble() > delta * 14) continue;
            _rolling[i].Texture = Die(rolling ? Random.Shared.Next(1, 7) : _s.Rolled[i], Hex(_s.Turn), "#ffffff");
            _rolling[i].Rotation = rolling ? (float)Random.Shared.NextDouble() * 1.2f - 0.6f : 0;
        }

        if (!rolling) _rollUntil = 0;
    }

    protected override void Auto()
    {
        if (!Press("주사위")) Press("casino-");
    }

    private static string Hex(int seat) => "#" + Ui.Seat(seat).ToHtml(false);

    private static Texture2D Die(int value, string color, string pip)
    {
        var spots = value switch
        {
            1 => new[] { (20, 20) },
            2 => new[] { (12, 12), (28, 28) },
            3 => new[] { (11, 11), (20, 20), (29, 29) },
            4 => new[] { (12, 12), (28, 12), (12, 28), (28, 28) },
            5 => new[] { (11, 11), (29, 11), (20, 20), (11, 29), (29, 29) },
            _ => new[] { (12, 10), (12, 20), (12, 30), (28, 10), (28, 20), (28, 30) },
        };
        return Ui.Svg("0 0 40 40", $"<rect x='1' y='1' width='38' height='38' rx='8' fill='{color}' stroke='#00000055'/>"
            + string.Concat(spots.Select(s => $"<circle cx='{s.Item1}' cy='{s.Item2}' r='3.8' fill='{pip}'/>")), 4);
    }
}
