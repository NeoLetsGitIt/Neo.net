using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>컬러 원카드: 낼 수 있는 카드만 밝고, 만능 카드는 색을 묻는다.</summary>
public partial class ColorCardsView : TableView
{
    private static readonly Dictionary<char, string> Hues = new() { ['r'] = "#d64545", ['y'] = "#d99a00", ['g'] = "#2e9e5b", ['b'] = "#2f6fd0", ['w'] = "#2a2f38" };
    private static readonly Dictionary<char, string> HueNames = new() { ['r'] = "빨강", ['y'] = "노랑", ['g'] = "초록", ['b'] = "파랑" };

    private ColorCardsState _s = null!;
    private bool _dropped;

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.ColorCardsState);
        _dropped = !first && (before.Top != _s.Top || before.Counts.Sum() > _s.Counts.Sum());
        if (first) return;
        if (_dropped) Sfx.Flip();
        else if (before.Counts.Sum() != _s.Counts.Sum()) Sfx.Tap();
    }

    protected override void Build()
    {
        People(i => $"{_s.Counts[i]}장" + (_s.Counts[i] != 1 ? "" : _s.Called[i] ? " 한 장!" : _s.Forgot == i ? " 외치지 않음" : ""));

        var piles = Top.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        piles.AddThemeConstantOverride("separation", 26);
        var canDraw = Mine && _s.Drawn is null;
        var deck = piles.Add(Face("draw", new Vector2(150, 225), new Color("2a2f38"), canDraw ? () => Ui.Run(() => Send("draw")) : null,
            canDraw && _s.Playable.Count == 0 ? Ui.Gold : Ui.Soft, 18));
        Fill(deck, Ui.Text($"뽑기\n{_s.Deck}", 30, center: true));
        var top = piles.Add(Face("top", new Vector2(150, 225), Colors.Transparent, null));
        Card(top, _s.Top);
        if (_dropped) Pop(top, 1.35f);
        var now = piles.Add(new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        now.Add(Panel(new Color(Hues[_s.Color[0]]), 14, 14)).Add(Ui.Text(HueNames[_s.Color[0]], 30, center: true, wrap: false));
        now.Add(Ui.Picture(Ui.Svg("0 0 60 30", $"<path d='{(_s.Dir > 0 ? "M6 15 H50 M38 5 L51 15 L38 25" : "M54 15 H10 M22 5 L9 15 L22 25")}' fill='none' stroke='#cfe0d8' stroke-width='5'/>", 3), 90, 45));

        // 손패: 많아지면 카드가 작아진다
        var size = _s.Hand.Count switch { <= 8 => new Vector2(138, 207), <= 15 => new Vector2(112, 168), _ => new Vector2(88, 132) };
        var hand = Middle.Add(Flow(10));
        hand.SizeFlagsVertical = SizeFlags.ExpandFill;
        hand.Alignment = FlowContainer.AlignmentMode.Center;
        foreach (var card in _s.Hand)
        {
            var ok = Mine && _s.Playable.Contains(card);
            var face = hand.Add(Face($"card-{card}", size, Colors.Transparent, ok ? () => Choose(card) : null));
            Card(face, card);
            if (Mine && !ok) face.Modulate = new Color(1, 1, 1, 0.45f);
            if (card == _s.Drawn) Pop(face);
        }

        var actions = Bottom.Add(Flow(12));
        if ((_s.Hand.Count == 1 && _s.Forgot == You) || (Mine && _s.Hand.Count == 2))
        {
            var called = _s.Called[You];
            var call = actions.Add(Ui.Button(called ? "외쳤습니다" : "한 장!", () => Send("call"), size: 34));
            call.Disabled = called;
            Ui.Paint(call, Ui.Gold, Ui.Ink);
        }

        if (_s.Forgot >= 0 && _s.Forgot != You && !Over) actions.Add(Ui.Button($"{Who(_s.Forgot)} 잡기!", () => Send("catch"), size: 34));
        if (Mine && _s.Drawn is not null) actions.Add(Ui.Button("내지 않고 넘기기", () => Send("pass"), plain: true));
        Hint(!Mine ? WaitingFor() : _s.Playable.Count > 0 ? "낼 카드를 고르세요" : _s.Drawn is null ? "낼 카드가 없습니다. 뽑으세요" : "낼 수 없는 카드입니다. 넘기세요");
    }

    protected override void Auto()
    {
        if (Press("한 장!") || Press("color-") || Press("card-") || Press("내지 않고")) return;
        Press("draw");
    }

    private void Choose(string card)
    {
        if (card[0] != 'w')
        {
            Ui.Run(() => Send("play", ("card", card)));
            return;
        }

        var grid = Ask("어떤 색으로 바꿀까요?").Add(new GridContainer { Columns = 2 });
        grid.AddThemeConstantOverride("h_separation", 14);
        grid.AddThemeConstantOverride("v_separation", 14);
        foreach (var (hue, name) in HueNames)
        {
            var pick = grid.Add(Face($"color-{hue}", new Vector2(0, 150), new Color(Hues[hue]), () => Ui.Run(() => Answer("play", ("card", card), ("color", hue.ToString()))), radius: 18));
            pick.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Fill(pick, Ui.Text(name, 34, center: true));
        }
    }

    /// <summary>카드 그림. 기호는 그림으로, 숫자는 글자로 얹는다.</summary>
    private static void Card(Button face, string card)
    {
        var wild = card[0] == 'w';
        var mark = card switch
        {
            _ when card == "w" => "<path d='M30 34 l3.4 7.2 7.8 1 -5.700 5.500 1.400 7.800 -6.900 -3.800 -6.900 3.800 1.400 -7.800 -5.700 -5.500 7.800 -1 z' fill='#fff'/>",
            _ when card[1] == 'S' => "<circle cx='30' cy='45' r='13' fill='none' stroke='#fff' stroke-width='5'/><path d='M21 54 L39 36' stroke='#fff' stroke-width='5'/>",
            _ when card[1] == 'R' => "<path d='M18 38 H40 M33 30 L41 38 L33 46 M42 53 H20 M27 45 L19 53 L27 61' fill='none' stroke='#fff' stroke-width='4.500'/>",
            _ => "",
        };
        var art = $"<rect x='1' y='1' width='58' height='88' rx='9' fill='#fff' stroke='#00000033'/><rect x='5' y='5' width='50' height='80' rx='6' fill='{Hues[card[0]]}'/>"
            + (wild
                ? string.Concat("rybg".Select((c, i) => $"<path d='M0 0 V-22 A22 22 0 0 1 22 0 Z' fill='{Hues[c]}' transform='translate(30 45) rotate({i * 90})'/>")) + "<circle cx='30' cy='45' r='13' fill='#2a2f38'/>"
                : "<path d='M8 62 Q30 36 52 28 V20 Q30 28 8 54 Z' fill='#ffffff' fill-opacity='0.18'/>") + mark;
        Fill(face, Ui.Picture(Ui.Svg("0 0 60 90", art, 5), 0, 0));
        if (mark.Length > 0) return;
        var width = face.CustomMinimumSize.X;
        Fill(face, Ui.Text(card[1] == 'D' ? wild ? "+4" : "+2" : card[1..], (int)(width * (wild ? 0.27f : 0.5f)), Colors.White, center: true, wrap: false));
    }
}
