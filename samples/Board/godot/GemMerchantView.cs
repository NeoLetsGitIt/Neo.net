using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;

namespace NeoBoard;

/// <summary>보석 상인: 보석을 눌러 모으고, 카드를 누르면 크게 보며 사거나 예약한다.</summary>
public partial class GemMerchantView : TableView
{
    private static readonly Color[] Hues = { new("e3f5ff"), new("b9d6ff"), new("b3efc7"), new("ffc0ca"), new("c9c3de") };
    private static readonly string[] Guests = { "rabbit", "bear", "cat", "panda", "fox", "koala", "penguin", "pig", "frog", "chick" };
    private static readonly string[] Names = { Texts.Get("gem_merchant.diamond"), Texts.Get("gem_merchant.sapphire"), Texts.Get("gem_merchant.emerald"), Texts.Get("gem_merchant.ruby"), Texts.Get("gem_merchant.onyx"), Texts.Get("gem_merchant.gold") };
    private static readonly Color[] Tiers = { new("3fae6b"), new("ef9a1f"), new("8a5fe0") };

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
            var row = nobles.Add(Panel(new Color("e9d8ff"), 26, 8)).Add(new HBoxContainer());
            row.AddThemeConstantOverride("separation", 6);
            row.Add(Ui.Picture(GameArt.Get(Guests[noble.Id % Guests.Length] + "-happy"), 46, 46));
            row.Add(Ui.Text(Texts.Get("common.points", _s.Limits.Noble), 23, new Color("7a4fc4"), wrap: false));
            for (var c = 0; c < noble.Need.Count; c++) if (noble.Need[c] > 0) row.Add(Count(c, noble.Need[c], 22));
        }

        if (_s.LastRound) Top.Add(Ui.Text(Texts.Get("gem_merchant.last_round"), 24, Ui.Bad, center: true));

        for (var tier = 2; tier >= 0; tier--)
        {
            var level = tier;
            var row = Middle.Add(new HBoxContainer());
            row.AddThemeConstantOverride("separation", 8);
            var can = MyTurn && _s.Reserved[You].Count < _s.Limits.Reserved && _s.Decks[tier] > 0;
            var deck = row.Add(Face($"deck-{tier}", new Vector2(72, 158), Tiers[tier], can ? () => ReserveDeck(level) : null, new Color(Colors.White, 0.6f), 22, 4));
            Fill(deck, Ui.Text(Texts.Get("gem_merchant.pile_label", tier + 1, _s.Decks[tier]), 20, Colors.White, center: true, wrap: false));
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
        if (MyTurn && _picked.Count > 0) Bottom.Add(Ui.Button(Texts.Get("gem_merchant.take_gems"), () => Send("take", ("colors", Array(_picked))))).Disabled = !Complete;
        if (_s.CanPass && Mine) Bottom.Add(Ui.Button(Texts.Get("common.pass"), () => Send("pass")));
        if (Mine && _s.Returning) Return();
        Hint(!Mine ? WaitingFor() : _s.Returning ? Texts.Get("gem_merchant.hint_return", _s.Limits.Tokens) : _picked.Count > 0 ? Texts.Get("gem_merchant.hint_pair") : Texts.Get("gem_merchant.hint_choose_native"), Mine && _s.Returning);
    }

    protected override void Auto()
    {
        if (_s.Returning)
        {
            if (!Press(Texts.Get("gem_merchant.return"))) Press("back-");
            return;
        }

        if (Press(Texts.Get("gem_merchant.buy")) || Press(Texts.Get("gem_merchant.take_gems")) || Press(Texts.Get("common.pass"))) return;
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
        else if (has == 1 && _picked.Count == 1 && _s.Bank[c] >= _s.Limits.Pair) _picked.Add(c);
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
            var token = row.Add(Face($"{id}-{c}", new Vector2(0, 112), mark > 0 ? Ui.Sun : Colors.White, can(c) ? () => pressed(c) : null, mark > 0 ? Ui.Gold : null, 28));
            token.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            if (counts[c] == 0) token.Modulate = new Color(1, 1, 1, 0.5f);
            var box = Fill(token, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }, 4);
            box.AddThemeConstantOverride("separation", 0);
            box.Add(Ui.Picture(Gem(c), 0, 62));
            box.Add(Ui.Text(mark > 0 ? $"{counts[c]} ({sign}{mark})" : counts[c].ToString(), 24, mark > 0 ? Ui.Bad : Ui.Ink, center: true, wrap: false));
            Quiet(token);
        }
    }

    private void Merchant(int seat)
    {
        var now = !Over && _s.Turn == seat;
        var box = Middle.Add(Panel(now ? Ui.Sun : Ui.Lilac, 26, 14, now ? Ui.Gold : Ui.Lilac, 3)).Add(new VBoxContainer());
        box.AddThemeConstantOverride("separation", 6);
        var head = box.Add(new HBoxContainer());
        var avatar = head.Add(Ui.Avatar(seat, size: 48));
        if (now) Hop(avatar);
        head.Add(Ui.Text(seat == You ? Texts.Get("common.me") : Who(seat), 25));
        head.Add(Ui.Text(Texts.Get("gem_merchant.card_label", _s.CardCounts[seat], _s.NobleCounts[seat] > 0 ? Texts.Get("gem_merchant.nobles_mark", _s.NobleCounts[seat]) : ""), 21, Ui.Soft, wrap: false));
        head.Add(Ui.Text(Texts.Get("common.points", _s.Scores[seat]), 30, Ui.Bad, wrap: false));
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
        reserved.Add(Ui.Text(Texts.Get("gem_merchant.reserve"), 20, Ui.Soft, wrap: false));
        foreach (var card in _s.Reserved[seat])
        {
            if (card.Hidden) Fill(reserved.Add(Face("hidden", new Vector2(140, 130), Tiers[card.Tier], null, new Color(Colors.White, 0.6f), 22, 4)), Ui.Text("?", 44, Colors.White, center: true));
            else reserved.Add(Card(card, new Vector2(140, 130), seat == You ? () => Detail(card) : null));
        }
    }

    private void ReserveDeck(int tier)
    {
        var box = Ask(Texts.Get("gem_merchant.reserve_pile", tier + 1));
        box.Add(Ui.Text(Texts.Get("gem_merchant.reserve_hidden", _s.Bank[5] > 0 ? Texts.Get("gem_merchant.gets_gold") : ""), 26, Ui.Ink));
        box.Add(Ui.Button(Texts.Get("gem_merchant.reserve_do"), () => Answer("reserve", ("tier", tier))));
    }

    private void Detail(GemCard card)
    {
        var box = Ask(Texts.Get("gem_merchant.card_title", Names[card.Bonus]));
        var row = box.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        row.Add(Card(card, new Vector2(230, 280), null));
        var side = row.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center });
        side.Add(Ui.Text(Texts.Get("gem_merchant.bonus_explained", card.Points > 0 ? Texts.Get("gem_merchant.points_prefix", card.Points) : "", Names[card.Bonus]), 24, Ui.Ink));
        side.Add(Ui.Button(Texts.Get("gem_merchant.buy"), () => Answer("buy", ("card", card.Id)))).Disabled = !MyTurn || !_s.Buyable.Contains(card.Id);
        if (Open(_s).Contains(card.Id))
        {
            side.Add(Ui.Button(Texts.Get("gem_merchant.reserve_with", _s.Bank[5] > 0 ? Texts.Get("gem_merchant.plus_gold") : ""), () => Answer("reserve", ("card", card.Id)), plain: true, size: 25)).Disabled = !MyTurn || _s.Reserved[You].Count >= _s.Limits.Reserved;
        }

        if (!MyTurn) side.Add(Ui.Text(Texts.Get("gem_merchant.on_my_turn"), 21, Ui.Ink));
    }

    private void Return()
    {
        var over = _s.Gems[You].Sum() - _s.Limits.Tokens;
        Bottom.Add(Ui.Text(Texts.Get("gem_merchant.return_mine", over), 27, Ui.Bad, center: true));
        Tokens(Bottom, "back", _s.Gems[You], c => _back[c], c => _s.Gems[You][c] > 0, c =>
        {
            _back[c] = _back[c] < _s.Gems[You][c] && _back.Sum() < over ? _back[c] + 1 : 0;
            Redraw();
        }, "-");
        Bottom.Add(Ui.Button(Texts.Get("gem_merchant.return"), () => Send("return", ("gems", Array(_back))))).Disabled = _back.Sum() != over;
    }

    private Button Card(GemCard card, Vector2 size, Action? pressed)
    {
        var can = MyTurn && _s.Buyable.Contains(card.Id);
        var face = Face($"gem-card-{card.Id}", size, Hues[card.Bonus], pressed, can ? Ui.Gold : Colors.White, 24, can ? 7 : 5);
        var box = Fill(face, new VBoxContainer(), 8);
        box.AddThemeConstantOverride("separation", 2);
        var head = box.Add(new HBoxContainer());
        head.Add(Ui.Text(card.Points > 0 ? card.Points.ToString() : "", (int)(size.Y * 0.27f), Ui.Ink));
        head.Add(Ui.Picture(Gem(card.Bonus), size.Y * 0.34f, size.Y * 0.34f));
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

    private static Texture2D Gem(int c) => GameArt.Get($"gem-{c}");
}
