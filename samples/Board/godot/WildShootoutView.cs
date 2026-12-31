using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;

namespace NeoBoard;

/// <summary>황야의 결투: 카드를 고르면 노릴 수 있는 사람이 빛난다. 총격을 받으면 아래에서 바로 대답한다.</summary>
public partial class WildShootoutView : TableView
{
    private static readonly Dictionary<string, string> Roles = new() { ["Sheriff"] = Texts.Get("wild_shootout.sheriff"), ["Deputy"] = Texts.Get("wild_shootout.deputy"), ["Outlaw"] = Texts.Get("wild_shootout.outlaw"), ["Renegade"] = Texts.Get("wild_shootout.renegade") };

    private static readonly Dictionary<string, string> Asks = new()
    {
        ["shot"] = Texts.Get("wild_shootout.hint_fire"),
        ["raid"] = Texts.Get("wild_shootout.hint_raid"),
        ["duel"] = Texts.Get("wild_shootout.hint_duel"),
        ["store"] = Texts.Get("wild_shootout.hint_store"),
        ["peek"] = Texts.Get("wild_shootout.hint_peek"),
    };

    private readonly HashSet<int> _marked = new();
    private WildShootoutState _s = null!;
    private int? _chosen;
    private bool _healing;
    private bool _stealing;

    private Gunman Me => _s.Players[You];

    private WestAsk? Asked => Mine && _s.Ask is { } ask && ask.Seat == You ? ask : null;

    private bool MyTurn => Mine && _s.Ask is null;

    private bool Discarding => MyTurn && _s.Phase == "discard";

    private int Excess => Math.Max(0, Me.Hand - Me.Hp);

    private WestHandCard? Chosen => _s.Hand.FirstOrDefault(c => c.Id == _chosen);

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.WildShootoutState);
        if (first) return;
        if (Enumerable.Range(0, _s.Players.Count).Any(i => _s.Players[i].Hp < before.Players[i].Hp)) Sfx.Shot(Me.Hp < before.Players[You].Hp);
        else if (_s.Ask is { Kind: "shot" or "duel" or "raid" } && before.Ask != _s.Ask) Sfx.Shot(_s.Ask.Seat == You);
        else if (_s.Discard?.Id != before.Discard?.Id) Sfx.Tap();
        else if (_s.Deck != before.Deck) Sfx.Flip();
    }

    protected override string Moment() => $"{Mine}/{_s.Phase}/{_s.Turn}/{_s.Ask}/{string.Join(",", _s.Hand.Select(c => c.Id))}";

    protected override void Reset()
    {
        _chosen = null;
        _marked.Clear();
        _healing = false;
        _stealing = false;
    }

    protected override void Build()
    {
        Top.Add(Ui.Text(Texts.Get("wild_shootout.pile_line", _s.Deck, _s.Discard is { } top ? Texts.Get("wild_shootout.discard_pile", top.Name) : ""), 21, Ui.Soft, center: true));
        var grid = Middle.Add(new GridContainer { Columns = 2 });
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 10);
        for (var i = 0; i < _s.Players.Count; i++) grid.Add(Person((You + i) % _s.Players.Count));

        if (_s.Open.Count > 0)
        {
            var open = Middle.Add(Flow(8));
            foreach (var card in _s.Open) open.Add(Card($"open-{card.Id}", card.Kind, card.Name, card.Suit, card.Rank, Asked is null ? null : () => Ui.Run(() => Send("pick", ("card", card.Id))), Asked is not null, false));
        }

        Hint(HintText(), Asked is not null);
        Actions(Bottom.Add(Flow(10)));
        var hand = Bottom.Add(Flow(8));
        foreach (var c in _s.Hand)
        {
            var usable = Asked is not null ? c.Answers : Discarding || _healing || (MyTurn && c.Playable);
            hand.Add(Card($"hand-{c.Id}", c.Kind, c.Name, c.Suit, c.Rank, Mine ? () => Tap(c) : null, usable, _chosen == c.Id || _marked.Contains(c.Id)));
        }
    }

    protected override void Auto()
    {
        if (Asked is { } ask)
        {
            if (ask.Kind is "store" or "peek") Press("open-");
            else if (_s.Hand.FirstOrDefault(c => c.Answers) is { } answer) Press($"hand-{answer.Id}");
            else Press(Texts.Get("wild_shootout.take_hit"));
            return;
        }

        if (_s.Phase == "draw")
        {
            Press(Texts.Get("wild_shootout.draw"));
            return;
        }

        if (Discarding)
        {
            if (!Press(Texts.Get("wild_shootout.discard_end"))) Press($"hand-{_s.Hand.First(c => !_marked.Contains(c.Id)).Id}");
            return;
        }

        if (Press(Texts.Get("wild_shootout.from_hand")) || Press("pick-") || Press("target-") || Press("use")) return;
        var next = _s.Hand.FirstOrDefault(c => c.Playable && c.Kind is not ("saloon" or "beer" or "gun1") && c.Id != _chosen);
        if (next is not null && Chosen is null) Press($"hand-{next.Id}");
        else Press(Texts.Get("wild_shootout.end_turn"));
    }

    private string HintText()
    {
        if (Over) return "";
        if (Asked is { } ask) return Asks.GetValueOrDefault(ask.Kind, "") + (ask.Need > 1 ? Texts.Get("wild_shootout.needs_missed", ask.Need) : "");
        if (!Mine) return WaitingFor();
        if (_stealing) return Texts.Get("wild_shootout.hint_pickpocket");
        if (_healing) return Texts.Get("wild_shootout.hint_medic");
        if (_s.Phase == "draw") return Texts.Get("wild_shootout.hint_draw");
        if (Discarding) return Texts.Get("wild_shootout.hint_discard", Excess);
        if (Chosen is not { } card) return Texts.Get("wild_shootout.hint_play");
        var effect = card.Effect;
        return !card.NeedsTarget ? effect : card.Targets.Count > 0 ? Texts.Get("wild_shootout.hint_card_target", effect) : Texts.Get("wild_shootout.hint_no_target");
    }

    private void Actions(HFlowContainer row)
    {
        if (Asked is { Kind: "shot" or "raid" or "duel" }) row.Add(Ui.Button(Texts.Get("wild_shootout.take_hit"), () => Send("take"), size: 32));
        if (!MyTurn) return;
        switch (_s.Phase)
        {
            case "draw":
                row.Add(Ui.Button(Texts.Get("wild_shootout.draw"), () => Send("draw"), size: 32));
                if (Me.Character.Id == "scavenger" && _s.Discard is { } discard) row.Add(Ui.Button(Texts.Get("wild_shootout.draw_discard", discard.Name), () => Send("draw", ("from", "discard")), plain: true, size: 24));
                if (Me.Character.Id == "pickpocket") row.Add(Ui.Button(Texts.Get("wild_shootout.draw_from_other"), () => Change(() => _stealing = !_stealing), plain: true, size: 24));
                break;
            case "play":
                if (Chosen is { NeedsTarget: false } card)
                {
                    var use = row.Add(Ui.Button(Texts.Get("wild_shootout.use_card", card.Name), () => Send("play", ("card", card.Id)), size: 30));
                    use.SetMeta("id", "use");
                    use.Disabled = !card.Playable;
                }

                if (Me.Character.Id == "medic")
                {
                    if (_healing) row.Add(Ui.Button(Texts.Get("wild_shootout.medic_do"), () => Send("heal", ("cards", Array(_marked))), size: 26)).Disabled = _marked.Count != 2;
                    else row.Add(Ui.Button(Texts.Get("wild_shootout.medic_short"), () => Change(() => _healing = true), plain: true, size: 24)).Disabled = _s.Hand.Count < 2 || Me.Hp >= Me.MaxHp;
                }

                row.Add(Ui.Button(Texts.Get("wild_shootout.end_turn"), () => Send("end"), plain: true));
                break;
            case "discard":
                row.Add(Ui.Button(Texts.Get("wild_shootout.discard_end"), () => Send("discard", ("cards", Array(_marked))))).Disabled = _marked.Count != Excess;
                break;
        }
    }

    private static JsonArray Array(IEnumerable<int> items) => new(items.Select(i => (JsonNode?)i).ToArray());

    private void Change(Action change)
    {
        change();
        Redraw();
    }

    private bool CanHit(int seat) => _stealing
        ? seat != You && _s.Players[seat].Alive && _s.Players[seat].Hand > 0
        : MyTurn && Chosen is { NeedsTarget: true } card && card.Targets.Contains(seat);

    private Button Person(int seat)
    {
        var g = _s.Players[seat];
        var can = CanHit(seat);
        var now = !Over && Play.Waiting.Contains(seat);
        var face = Face($"target-{seat}", new Vector2(0, 216), can ? new Color("ffdbe1") : now ? Ui.Sun : Colors.White, can ? () => Hit(seat) : null, can ? Ui.Accent : now ? Ui.Gold : null, 28, 5);
        face.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        if (!g.Alive) face.Modulate = new Color(1, 1, 1, 0.45f);
        var box = Fill(face, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }, 10);
        box.AddThemeConstantOverride("separation", 3);
        var head = box.Add(new HBoxContainer());
        var avatar = head.Add(Ui.Avatar(seat, !g.Alive ? "sleep" : g.Hp <= 1 ? "sad" : "idle", 60));
        var hat = Ui.Picture(GameArt.Get("hat"), 64, 36);
        hat.TopLevel = false;
        avatar.Add(new Control { MouseFilter = MouseFilterEnum.Ignore }).Add(hat).Position = new Vector2(-6, -18);
        var title = head.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center });
        title.AddThemeConstantOverride("separation", -2);
        title.Add(Ui.Text(seat == You ? Texts.Get("common.me") : Who(seat), 23, wrap: false)).ClipText = true;
        var part = title.Add(new HBoxContainer());
        part.AddThemeConstantOverride("separation", 4);
        if (g.Role is not null) part.Add(Ui.Picture(GameArt.Get($"role-{g.Role}"), 26, 26));
        part.Add(Ui.Text((g.Role is null ? Texts.Get("wild_shootout.role_unknown") : Roles[g.Role]) + (g.Alive ? "" : Texts.Get("wild_shootout.fallen_tag")), 20, Ui.Soft, wrap: false));
        var life = box.Add(new HBoxContainer());
        life.AddThemeConstantOverride("separation", 2);
        for (var i = 0; i < g.MaxHp; i++)
        {
            life.Add(Ui.Picture(GameArt.Get(i < g.Hp ? "heart" : "heart-empty"), 28, 28));
        }

        life.Add(Ui.Text(Texts.Get("wild_shootout.hand_native", g.Hand), 20, wrap: false));
        box.Add(Ui.Text(Texts.Get("wild_shootout.range_line", g.Range, g.Distance > 0 ? Texts.Get("wild_shootout.distance_tag", g.Distance) : "", g.Character.Name), 18, Ui.Soft, wrap: false)).ClipText = true;
        box.Add(Ui.Text(g.Character.Ability, 17, Ui.Soft));
        if (g.Table.Count > 0)
        {
            var gear = box.Add(new HBoxContainer());
            gear.AddThemeConstantOverride("separation", 4);
            foreach (var card in g.Table) gear.Add(Ui.Picture(Picture(card.Kind), 34, 34));
            var names = gear.Add(Ui.Text(string.Join(", ", g.Table.Select(c => c.Name)), 17, wrap: false));
            names.ClipText = true;
            names.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        }

        Quiet(face);
        return face;
    }

    private void Hit(int seat)
    {
        if (_stealing)
        {
            Ui.Run(() => Send("draw", ("from", "player"), ("target", seat)));
            return;
        }

        if (Chosen is not { } card) return;
        var target = _s.Players[seat];
        if (card.Kind is not ("steal" or "drop") || target.Table.Count == 0)
        {
            Ui.Run(() => Send("play", ("card", card.Id), ("target", seat)));
            return;
        }

        var box = Ask(Texts.Get("wild_shootout.steal_title"));
        if (target.Hand > 0) box.Add(Ui.Button(Texts.Get("wild_shootout.from_hand"), () => Answer("play", ("card", card.Id), ("target", seat))));
        foreach (var gear in target.Table)
        {
            box.Add(Ui.Button(gear.Name, () => Answer("play", ("card", card.Id), ("target", seat), ("pick", gear.Id)), plain: true)).SetMeta("id", $"pick-{gear.Id}");
        }
    }

    private void Tap(WestHandCard card)
    {
        if (Asked is not null)
        {
            if (card.Answers) Ui.Run(() => Send("respond", ("card", card.Id)));
            return;
        }

        if (Discarding || _healing)
        {
            if (!_marked.Remove(card.Id) && _marked.Count < (_healing ? 2 : Excess)) _marked.Add(card.Id);
        }
        else _chosen = _chosen == card.Id ? null : card.Id;
        Redraw();
    }

    private static Texture2D Picture(string kind) => GameArt.Get("west-" + (kind.StartsWith("gun", StringComparison.Ordinal) ? "gun" : kind));

    private Button Card(string id, string kind, string name, string suit, int rank, Action? pressed, bool usable, bool picked)
    {
        var many = _s.Hand.Count > 6;
        var size = many ? new Vector2(88, 128) : new Vector2(104, 148);
        var gear = kind is not ("fire" or "missed" or "beer" or "saloon" or "stage" or "bank" or "store" or "steal" or "drop" or "duel" or "raid" or "gatling");
        var face = Face(id, size, picked ? new Color("ffe08a") : new Color(gear ? "d8ebff" : "ffebcf"), pressed, picked ? Ui.Accent : usable ? Ui.Gold : Colors.White, 20, 5);
        if (Mine && !usable && !picked) face.Modulate = new Color(0.85f, 0.81f, 0.87f);
        var box = Fill(face, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }, 7);
        box.AddThemeConstantOverride("separation", 2);
        box.Add(Ui.Picture(Picture(kind), 0, many ? 50 : 62));
        box.Add(Ui.Text(name, name.Length > 4 ? 15 : many ? 18 : 21, Ui.Ink, center: true, wrap: false));
        var foot = box.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        foot.AddThemeConstantOverride("separation", 3);
        foot.Add(Ui.Picture(GameArt.Get("suit-" + suit), 18, 18));
        foot.Add(Ui.Text(rank switch { 11 => "J", 12 => "Q", 13 => "K", 14 => "A", _ => rank.ToString() }, 18, Ui.Ink, wrap: false));
        Quiet(face);
        return face;
    }
}
