using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>컬러 원카드: 낼 수 있는 카드만 밝고, 만능 카드는 색을 묻는다.</summary>
public partial class ColorCardsView : TableView
{
    private static readonly Dictionary<char, string> Hues = new() { ['r'] = "f2495c", ['y'] = "f5b01c", ['g'] = "2fa862", ['b'] = "3d87f0", ['w'] = "5a4391" };
    private static readonly Dictionary<char, string> HueNames = new() { ['r'] = Texts.Get("color_cards.red"), ['y'] = Texts.Get("color_cards.yellow"), ['g'] = Texts.Get("color_cards.green"), ['b'] = Texts.Get("color_cards.blue") };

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
        People(i => Texts.Get("color_cards.hand_count", _s.Counts[i], _s.Counts[i] != 1 ? "" : _s.Called[i] ? Texts.Get("color_cards.tag_one_card") : _s.Forgot == i ? Texts.Get("color_cards.tag_not_called") : ""));

        var middle = Top.Add(Panel(new Color(Hues[_s.Color[0]]).Lerp(Colors.White, 0.76f), 34, 18));
        var piles = middle.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        piles.AddThemeConstantOverride("separation", 26);
        var canDraw = Mine && _s.Drawn is null;
        var deck = piles.Add(Face("draw", new Vector2(150, 225), Colors.Transparent, canDraw ? () => Ui.Run(() => Send("draw")) : null,
            canDraw && _s.Playable.Count == 0 ? Ui.Accent : null, 28, 5));
        Fill(deck, Ui.Picture(GameArt.Get("card-back", pixels: 460), 0, 0));
        var left = Fill(deck, Ui.Text(Texts.Get("color_cards.draw", _s.Deck), 25, Colors.White, center: true, wrap: false));
        (left.AnchorTop, left.OffsetTop, left.OffsetBottom) = (1, -56, -18);
        var top = piles.Add(Face("top", new Vector2(150, 225), Colors.Transparent, null));
        Card(top, _s.Top);
        if (_dropped) Pop(top, 1.35f);
        var now = piles.Add(new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        now.Add(Panel(new Color(Hues[_s.Color[0]]), 30, 16, Colors.White, 5)).Add(Ui.Text(HueNames[_s.Color[0]], 30, Colors.White, center: true, wrap: false));
        var way = now.Add(Panel(new Color("7a5ad1"), 24, 8)).Add(Ui.Picture(GameArt.Get("arrow"), 72, 50));
        way.FlipH = _s.Dir < 0;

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
            if (Mine && !ok) face.Modulate = new Color(0.82f, 0.78f, 0.84f);
            if (card == _s.Drawn) Pop(face);
        }

        var actions = Bottom.Add(Flow(12));
        if ((_s.Hand.Count == 1 && _s.Forgot == You) || (Mine && _s.Hand.Count == 2))
        {
            var called = _s.Called[You];
            var call = actions.Add(Ui.Button(called ? Texts.Get("color_cards.did_call") : Texts.Get("color_cards.one_card"), () => Send("call"), size: 34));
            call.Disabled = called;
            Ui.Paint(call, Ui.Accent, Colors.White);
        }

        if (_s.Forgot >= 0 && _s.Forgot != You && !Over) actions.Add(Ui.Button(Texts.Get("color_cards.catch", Who(_s.Forgot)), () => Send("catch"), size: 34));
        if (Mine && _s.Drawn is not null) actions.Add(Ui.Button(Texts.Get("color_cards.pass"), () => Send("pass"), plain: true));
        Hint(!Mine ? WaitingFor() : _s.Playable.Count > 0 ? Texts.Get("color_cards.hint_choose") : _s.Drawn is null ? Texts.Get("color_cards.hint_draw") : Texts.Get("color_cards.hint_pass"));
    }

    protected override void Auto()
    {
        if (Press(Texts.Get("color_cards.one_card")) || Press("color-") || Press("card-") || Press(Texts.Get("color_cards.pass_short"))) return;
        Press("draw");
    }

    private void Choose(string card)
    {
        if (card[0] != 'w')
        {
            Ui.Run(() => Send("play", ("card", card)));
            return;
        }

        var grid = Ask(Texts.Get("color_cards.color_title")).Add(new GridContainer { Columns = 2 });
        grid.AddThemeConstantOverride("h_separation", 14);
        grid.AddThemeConstantOverride("v_separation", 14);
        foreach (var (hue, name) in HueNames)
        {
            var pick = grid.Add(Face($"color-{hue}", new Vector2(0, 150), new Color(Hues[hue]), () => Ui.Run(() => Answer("play", ("card", card), ("color", hue.ToString()))), radius: 34));
            pick.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Fill(pick, Ui.Text(name, 38, Colors.White, center: true));
        }
    }

    /// <summary>카드 그림. 기호는 그림으로, 숫자는 글자로 얹는다.</summary>
    private static void Card(Button face, string card)
    {
        var wild = card[0] == 'w';
        var kind = card.Length > 1 ? card[1] : ' ';
        var width = face.CustomMinimumSize.X;
        Fill(face, Ui.Picture(wild ? GameArt.Get(kind == 'D' ? "card-wild4" : "card-wild", pixels: 460) : GameArt.Get("card-base", new Color(Hues[card[0]]), 460), 0, 0));
        if (!wild && kind is 'S' or 'R')
        {
            var mark = Fill(face, Ui.Picture(GameArt.Get(kind == 'S' ? "card-skip" : "card-turn"), 0, 0));
            (mark.OffsetLeft, mark.OffsetRight) = (width * 0.2f, -width * 0.2f);
        }

        var label = kind is 'S' or 'R' or ' ' ? "" : kind == 'D' ? wild ? "+4" : "+2" : card[1..];
        if (label.Length == 0) return;
        var text = Fill(face, Ui.Text(label, (int)(width * (wild ? 0.32f : label.Length > 1 ? 0.48f : 0.62f)), Colors.White, center: true, wrap: false));
        text.AddThemeConstantOverride("outline_size", (int)(width * 0.07f));
        text.AddThemeColorOverride("font_outline_color", new Color(new Color(Hues[card[0]]).Darkened(0.35f), 0.7f));
    }
}
