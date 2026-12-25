using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;

namespace NeoBoard;

/// <summary>보석 상인: 보석을 눌러 모으고, 카드를 누르면 크게 보며 사거나 예약한다.</summary>
public partial class GemMerchantView : TableView
{
    private static readonly string[] Hues = { "#d3ebf7", "#2f6fd0", "#2e9e5b", "#d64545", "#3a3f4a", "#e0a100" };
    private static readonly string[] Names = { "다이아", "사파이어", "에메랄드", "루비", "오닉스", "황금" };
    private static readonly Color[] Tiers = { new("4c8b57"), new("b8862b"), new("3f64a8") };

    private readonly List<int> _picked = new();
    private GemMerchantState _s = null!;
    private HashSet<int> _new = new();
    private int[] _back = new int[6];

    private bool MyTurn => Mine && !_s.Returning;

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.GemMerchantState);
        if (first) return;
        _new = Open(_s).Except(Open(before)).ToHashSet();
        if (_s.CardCounts.Sum() != before.CardCounts.Sum()) Sfx.Coin();
        else if (_s.Bank.Sum() != before.Bank.Sum()) Sfx.Tap();
    }

    protected override string Moment() => $"{Mine}/{_s.Returning}/{_s.Turn}";

    protected override void Reset()
    {
        _picked.Clear();
        _back = new int[6];
    }

    protected override void Build()
    {
        var nobles = Top.Add(Flow(8));
        foreach (var noble in _s.Nobles)
        {
            var row = nobles.Add(Panel(new Color("6b4a7d"), 10, 10)).Add(new HBoxContainer());
            row.AddThemeConstantOverride("separation", 6);
            row.Add(Ui.Text("3점", 22, Ui.Gold, wrap: false));
            for (var c = 0; c < noble.Need.Count; c++) if (noble.Need[c] > 0) row.Add(Count(c, noble.Need[c], 22));
        }

        if (_s.LastRound) Top.Add(Ui.Text("마지막 라운드", 24, new Color("ffb39e"), center: true));

        for (var tier = 2; tier >= 0; tier--)
        {
            var level = tier;
            var row = Middle.Add(new HBoxContainer());
            row.AddThemeConstantOverride("separation", 8);
            var can = MyTurn && _s.Reserved[You].Count < 3 && _s.Decks[tier] > 0;
            var deck = row.Add(Face($"deck-{tier}", new Vector2(72, 158), Tiers[tier].Darkened(0.35f), can ? () => ReserveDeck(level) : null, Tiers[tier], 12, 3));
            Fill(deck, Ui.Text($"{tier + 1}단계\n{_s.Decks[tier]}장", 19, center: true, wrap: false));
            foreach (var card in _s.Market[tier])
            {
                if (card is null)
                {
                    row.Add(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
                    continue;
                }

                var face = row.Add(Card(card, new Vector2(0, 158), () => Detail(card)));
                face.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                if (_new.Contains(card.Id)) Pop(face, 0.7f);
            }
        }

        foreach (var seat in Enumerable.Range(0, Room.Players.Count).OrderBy(i => (i - You + Room.Players.Count) % Room.Players.Count)) Merchant(seat);

        Tokens(Bottom, "gem", _s.Bank, c => _picked.Count(p => p == c), c => MyTurn && c < 5 && _s.Bank[c] > 0, Pick, "+");
        if (MyTurn && _picked.Count > 0) Bottom.Add(Ui.Button("보석 가져가기", () => Send("take", ("colors", Array(_picked))))).Disabled = !Complete;
        if (_s.CanPass && Mine) Bottom.Add(Ui.Button("넘기기", () => Send("pass")));
        if (Mine && _s.Returning) Return();
        Hint(!Mine ? WaitingFor() : _s.Returning ? "토큰을 10개까지 돌려놓으세요" : _picked.Count > 0 ? "같은 보석을 두 번 누르면 2개입니다" : "보석을 고르거나 카드를 누르세요", Mine && _s.Returning);
    }

    protected override void Auto()
    {
        if (_s.Returning)
        {
            if (!Press("돌려놓기")) Press("back-");
            return;
        }

        if (Press("사기") || Press("보석 가져가기") || Press("넘기기")) return;
        if (_s.Buyable.Count > 0) Detail(Seen().First(c => c.Id == _s.Buyable[0]));
        else if (_picked.Count == 0 && _s.Bank.Take(5).All(n => n == 0)) Press("deck-");
        else
        {
            foreach (var c in Enumerable.Range(0, 5).Where(c => _s.Bank[c] > 0 && !_picked.Contains(c)).OrderBy(_ => Random.Shared.Next()).Take(3 - _picked.Count).ToList()) Press($"gem-{c}");
        }
    }

    private IEnumerable<GemCard> Seen() => _s.Market.SelectMany(r => r).OfType<GemCard>().Concat(_s.Reserved[You]);

    private static IEnumerable<int> Open(GemMerchantState s) => s.Market.SelectMany(r => r).OfType<GemCard>().Select(c => c.Id);

    private static JsonArray Array(IEnumerable<int> items) => new(items.Select(i => (JsonNode?)i).ToArray());

    /// <summary>서로 다른 셋(은행에 그만큼 없으면 있는 만큼), 또는 같은 것 둘.</summary>
    private bool Complete => (_picked.Count == 2 && _picked[0] == _picked[1])
        || (_picked.Distinct().Count() == _picked.Count && _picked.Count == Math.Min(3, _s.Bank.Take(5).Count(n => n > 0)));

    private void Pick(int c)
    {
        var has = _picked.Count(p => p == c);
        var pair = _picked.Count == 2 && _picked[0] == _picked[1];
        if (has == 0 && _picked.Count < 3 && !pair) _picked.Add(c);
        else if (has == 1 && _picked.Count == 1 && _s.Bank[c] >= 4) _picked.Add(c);
        else _picked.RemoveAll(p => p == c);
        Sfx.Tap();
        Redraw();
    }

    private void Tokens(VBoxContainer parent, string id, List<int> counts, Func<int, int> marked, Func<int, bool> can, Action<int> pressed, string sign)
    {
        var row = parent.Add(new HBoxContainer());
        row.AddThemeConstantOverride("separation", 8);
        for (var i = 0; i < 6; i++)
        {
            var c = i;
            var mark = marked(c);
            var token = row.Add(Face($"{id}-{c}", new Vector2(0, 112), Ui.FeltLight, can(c) ? () => pressed(c) : null, mark > 0 ? Ui.Gold : null, 16));
            token.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            if (counts[c] == 0) token.Modulate = new Color(1, 1, 1, 0.5f);
            var box = Fill(token, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }, 4);
            box.AddThemeConstantOverride("separation", 0);
            box.Add(Ui.Picture(Gem(c), 0, 56));
            box.Add(Ui.Text(mark > 0 ? $"{counts[c]} ({sign}{mark})" : counts[c].ToString(), 24, mark > 0 ? Ui.Gold : Ui.Paper, center: true, wrap: false));
            Quiet(token);
        }
    }

    private void Merchant(int seat)
    {
        var now = !Over && _s.Turn == seat;
        var box = Middle.Add(Panel(Ui.FeltLight, 12, 12, now ? Ui.Gold : Ui.FeltLight, 3)).Add(new VBoxContainer());
        box.AddThemeConstantOverride("separation", 6);
        var head = box.Add(new HBoxContainer());
        head.Add(Ui.Text(Who(seat) + (seat == You ? " (나)" : ""), 24, Ui.Seat(seat).Lightened(0.45f)));
        head.Add(Ui.Text($"카드 {_s.CardCounts[seat]}" + (_s.NobleCounts[seat] > 0 ? $" · 귀족 {_s.NobleCounts[seat]}" : ""), 21, Ui.Soft, wrap: false));
        head.Add(Ui.Text($"{_s.Scores[seat]}점", 28, Ui.Gold, wrap: false));
        var gems = box.Add(new HBoxContainer());
        for (var c = 0; c < 6; c++)
        {
            var cell = gems.Add(new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            cell.AddThemeConstantOverride("separation", 4);
            cell.Add(Ui.Picture(Gem(c), 28, 28));
            cell.Add(Ui.Text(_s.Gems[seat][c] + (c < 5 && _s.Bonuses[seat][c] > 0 ? $"+{_s.Bonuses[seat][c]}" : ""), 22, wrap: false));
        }

        if (_s.Reserved[seat].Count == 0) return;
        var reserved = box.Add(new HBoxContainer());
        reserved.Add(Ui.Text("예약", 20, Ui.Soft, wrap: false));
        foreach (var card in _s.Reserved[seat])
        {
            if (card.Hidden) Fill(reserved.Add(Face("hidden", new Vector2(140, 130), Tiers[card.Tier].Darkened(0.35f), null, Tiers[card.Tier], 12, 3)), Ui.Text("?", 40, center: true));
            else reserved.Add(Card(card, new Vector2(140, 130), seat == You ? () => Detail(card) : null));
        }
    }

    private void ReserveDeck(int tier)
    {
        var box = Ask($"{tier + 1}단계 더미에서 예약");
        box.Add(Ui.Text("맨 위 한 장을 나만 보고 예약합니다." + (_s.Bank[5] > 0 ? " 황금 1개를 받습니다." : ""), 26, Ui.Ink));
        box.Add(Ui.Button("예약하기", () => Answer("reserve", ("tier", tier))));
    }

    private void Detail(GemCard card)
    {
        var box = Ask($"{Names[card.Bonus]} 카드");
        var row = box.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        row.Add(Card(card, new Vector2(230, 280), null));
        var side = row.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center });
        side.Add(Ui.Text((card.Points > 0 ? $"{card.Points}점. " : "") + $"사면 {Names[card.Bonus]}를 영원히 1개 깎아 줍니다.", 24, Ui.Ink));
        side.Add(Ui.Button("사기", () => Answer("buy", ("card", card.Id)))).Disabled = !MyTurn || !_s.Buyable.Contains(card.Id);
        if (Open(_s).Contains(card.Id))
        {
            side.Add(Ui.Button("예약하기" + (_s.Bank[5] > 0 ? " (+황금 1)" : ""), () => Answer("reserve", ("card", card.Id)), plain: true, size: 25)).Disabled = !MyTurn || _s.Reserved[You].Count >= 3;
        }

        if (!MyTurn) side.Add(Ui.Text("내 차례에 할 수 있습니다.", 21, Ui.Ink));
    }

    private void Return()
    {
        var over = _s.Gems[You].Sum() - 10;
        Bottom.Add(Ui.Text($"내 토큰 {over}개를 돌려놓으세요", 27, Ui.Gold, center: true));
        Tokens(Bottom, "back", _s.Gems[You], c => _back[c], c => _s.Gems[You][c] > 0, c =>
        {
            _back[c] = _back[c] < _s.Gems[You][c] && _back.Sum() < over ? _back[c] + 1 : 0;
            Redraw();
        }, "-");
        Bottom.Add(Ui.Button("돌려놓기", () => Send("return", ("gems", Array(_back))))).Disabled = _back.Sum() != over;
    }

    private Button Card(GemCard card, Vector2 size, Action? pressed)
    {
        var can = MyTurn && _s.Buyable.Contains(card.Id);
        var face = Face($"gem-card-{card.Id}", size, new Color(Hues[card.Bonus]).Lerp(Ui.Paper, 0.78f), pressed, can ? Ui.Gold : Tiers[card.Tier], 12, can ? 6 : 3);
        var box = Fill(face, new VBoxContainer(), 8);
        box.AddThemeConstantOverride("separation", 2);
        var head = box.Add(new HBoxContainer());
        head.Add(Ui.Text(card.Points > 0 ? card.Points.ToString() : "", (int)(size.Y * 0.24f), Ui.Ink));
        head.Add(Ui.Picture(Gem(card.Bonus), size.Y * 0.27f, size.Y * 0.27f));
        box.Add(new Control { SizeFlagsVertical = SizeFlags.ExpandFill });
        var costs = box.Add(new GridContainer { Columns = 2 });
        costs.AddThemeConstantOverride("h_separation", 6);
        costs.AddThemeConstantOverride("v_separation", 0);
        for (var c = 0; c < 5; c++) if (card.Cost![c] > 0) costs.Add(Count(c, card.Cost[c], (int)(size.Y * 0.15f), Ui.Ink));
        Quiet(face);
        return face;
    }

    private static HBoxContainer Count(int c, int count, int size, Color? color = null)
    {
        var box = new HBoxContainer();
        box.AddThemeConstantOverride("separation", 2);
        box.Add(Ui.Picture(Gem(c), size * 1.1f, size * 1.1f));
        box.Add(Ui.Text(count.ToString(), size, color, wrap: false));
        return box;
    }

    private static Texture2D Gem(int c) => Ui.Svg("0 0 24 24", c == 5
        ? $"<circle cx='12' cy='12' r='9.500' fill='{Hues[5]}' stroke='#8a6200' stroke-width='1.500'/><circle cx='12' cy='12' r='6' fill='none' stroke='#8a6200'/>"
        : $"<path d='M6 4 H18 L22 10 L12 22 L2 10 Z' fill='{Hues[c]}' stroke='{(c == 0 ? "#4f6f82" : "#00000066")}'/><path d='M2 10 H22 M6 4 L9 10 L12 22 L15 10 L18 4' fill='none' stroke='{(c == 0 ? "#4f6f82" : "#ffffff")}' stroke-opacity='0.6'/>", 6);
}
