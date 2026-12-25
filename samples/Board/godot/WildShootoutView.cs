using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;

namespace NeoBoard;

/// <summary>황야의 결투: 카드를 고르면 노릴 수 있는 사람이 빛난다. 총격을 받으면 아래에서 바로 대답한다.</summary>
public partial class WildShootoutView : TableView
{
    private static readonly Dictionary<string, string> Roles = new() { ["Sheriff"] = "보안관", ["Deputy"] = "부관", ["Outlaw"] = "무법자", ["Renegade"] = "배신자" };

    private static readonly Dictionary<string, string> Effects = new()
    {
        ["fire"] = "사거리 안의 한 사람을 쏩니다. 한 차례에 한 번.",
        ["missed"] = "총격을 피합니다.",
        ["beer"] = "생명 1 회복. 죽을 피해를 받으면 자동으로 씁니다.",
        ["saloon"] = "모두 생명 1 회복.",
        ["stage"] = "카드 두 장 뽑기.",
        ["bank"] = "카드 세 장 뽑기.",
        ["store"] = "인원수만큼 펼쳐 나부터 한 장씩 가집니다.",
        ["steal"] = "거리 1인 사람의 카드 한 장을 가져옵니다.",
        ["drop"] = "누구든 카드 한 장을 버리게 합니다.",
        ["duel"] = "번갈아 총격을 냅니다. 못 내는 쪽이 피해 1.",
        ["raid"] = "다른 모두가 총격을 내거나 피해 1.",
        ["gatling"] = "다른 모두를 쏩니다.",
        ["barrel"] = "총격을 받을 때 1/4 확률로 피합니다.",
        ["mustang"] = "다른 사람에게 거리가 1 멀어 보입니다.",
        ["scope"] = "다른 사람이 1 가깝게 보입니다.",
        ["jail"] = "차례 시작에 1/4 확률로 탈출, 아니면 한 차례 쉽니다.",
        ["dynamite"] = "차례 시작에 판정해 터지면 피해 3, 아니면 다음 사람에게.",
        ["gun1"] = "사거리 1. 총격을 몇 번이든 쓸 수 있습니다.",
        ["gun2"] = "사거리 2.",
        ["gun3"] = "사거리 3.",
        ["gun4"] = "사거리 4.",
        ["gun5"] = "사거리 5.",
    };

    private static readonly Dictionary<string, string> Asks = new()
    {
        ["shot"] = "총격을 받았습니다! 회피하거나 피해를 받으세요",
        ["raid"] = "습격입니다! 총격 카드를 내거나 피해를 받으세요",
        ["duel"] = "결투! 총격 카드를 내거나 피해를 받으세요",
        ["store"] = "잡화점: 한 장을 고르세요",
        ["peek"] = "세 장 중 더미에 돌려놓을 한 장을 고르세요",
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
        Top.Add(Ui.Text($"더미 {_s.Deck}장" + (_s.Discard is { } top ? $" · 버린 카드: {top.Name}" : ""), 21, Ui.Soft, center: true));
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
            else Press("피해 받기");
            return;
        }

        if (_s.Phase == "draw")
        {
            Press("카드 뽑기");
            return;
        }

        if (Discarding)
        {
            if (!Press("버리고 마치기")) Press($"hand-{_s.Hand.First(c => !_marked.Contains(c.Id)).Id}");
            return;
        }

        if (Press("손패에서 아무거나") || Press("pick-") || Press("target-") || Press("use")) return;
        var next = _s.Hand.FirstOrDefault(c => c.Playable && c.Kind is not ("saloon" or "beer" or "gun1") && c.Id != _chosen);
        if (next is not null && Chosen is null) Press($"hand-{next.Id}");
        else Press("차례 마치기");
    }

    private string HintText()
    {
        if (Over) return "";
        if (Asked is { } ask) return Asks.GetValueOrDefault(ask.Kind, "") + (ask.Need > 1 ? $" (회피 {ask.Need}장 필요)" : "");
        if (!Mine) return WaitingFor();
        if (_stealing) return "카드를 뽑아 올 사람을 고르세요";
        if (_healing) return "버릴 카드 두 장을 고르세요";
        if (_s.Phase == "draw") return "카드를 뽑으세요";
        if (Discarding) return $"버릴 카드 {Excess}장을 고르세요";
        if (Chosen is not { } card) return "쓸 카드를 고르거나 차례를 마치세요";
        var effect = Effects.GetValueOrDefault(card.Kind, "");
        return !card.NeedsTarget ? effect : card.Targets.Count > 0 ? effect + " 대상을 고르세요." : "지금 쓸 수 있는 대상이 없습니다";
    }

    private void Actions(HFlowContainer row)
    {
        if (Asked is { Kind: "shot" or "raid" or "duel" }) row.Add(Ui.Button("피해 받기", () => Send("take"), size: 32));
        if (!MyTurn) return;
        switch (_s.Phase)
        {
            case "draw":
                row.Add(Ui.Button("카드 뽑기", () => Send("draw"), size: 32));
                if (Me.Character.Id == "scavenger" && _s.Discard is { } discard) row.Add(Ui.Button($"{discard.Name} 가져오고 한 장 뽑기", () => Send("draw", ("from", "discard")), plain: true, size: 24));
                if (Me.Character.Id == "pickpocket") row.Add(Ui.Button("남의 손에서 뽑기", () => Change(() => _stealing = !_stealing), plain: true, size: 24));
                break;
            case "play":
                if (Chosen is { NeedsTarget: false } card)
                {
                    var use = row.Add(Ui.Button($"{card.Name} 쓰기", () => Send("play", ("card", card.Id)), size: 30));
                    use.SetMeta("id", "use");
                    use.Disabled = !card.Playable;
                }

                if (Me.Character.Id == "medic")
                {
                    if (_healing) row.Add(Ui.Button("두 장 버리고 회복", () => Send("heal", ("cards", Array(_marked))), size: 26)).Disabled = _marked.Count != 2;
                    else row.Add(Ui.Button("회복 능력", () => Change(() => _healing = true), plain: true, size: 24)).Disabled = _s.Hand.Count < 2 || Me.Hp >= Me.MaxHp;
                }

                row.Add(Ui.Button("차례 마치기", () => Send("end"), plain: true));
                break;
            case "discard":
                row.Add(Ui.Button("버리고 마치기", () => Send("discard", ("cards", Array(_marked))))).Disabled = _marked.Count != Excess;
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
        title.Add(Ui.Text(seat == You ? "나" : Who(seat), 23, wrap: false)).ClipText = true;
        var part = title.Add(new HBoxContainer());
        part.AddThemeConstantOverride("separation", 4);
        if (g.Role is not null) part.Add(Ui.Picture(GameArt.Get($"role-{g.Role}"), 26, 26));
        part.Add(Ui.Text((g.Role is null ? "정체 불명" : Roles[g.Role]) + (g.Alive ? "" : " · 쓰러짐"), 20, Ui.Soft, wrap: false));
        var life = box.Add(new HBoxContainer());
        life.AddThemeConstantOverride("separation", 2);
        for (var i = 0; i < g.MaxHp; i++)
        {
            life.Add(Ui.Picture(GameArt.Get(i < g.Hp ? "heart" : "heart-empty"), 28, 28));
        }

        life.Add(Ui.Text($"  손패 {g.Hand}", 20, wrap: false));
        box.Add(Ui.Text($"사거리 {g.Range}" + (g.Distance > 0 ? $" · 거리 {g.Distance}" : "") + $" · {g.Character.Name}", 18, Ui.Soft, wrap: false)).ClipText = true;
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

        var box = Ask("어떤 카드를 노릴까요?");
        if (target.Hand > 0) box.Add(Ui.Button("손패에서 아무거나", () => Answer("play", ("card", card.Id), ("target", seat))));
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
        var gear = !Effects.ContainsKey(kind) || kind.StartsWith("gun", StringComparison.Ordinal) || kind is "barrel" or "mustang" or "scope" or "jail" or "dynamite";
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
