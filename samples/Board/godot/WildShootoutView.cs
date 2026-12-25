using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;

namespace NeoBoard;

/// <summary>황야의 결투: 카드를 고르면 노릴 수 있는 사람이 빛난다. 총격을 받으면 아래에서 바로 대답한다.</summary>
public partial class WildShootoutView : TableView
{
    private static readonly Dictionary<string, (string Name, Color Color)> Roles = new()
    {
        ["Sheriff"] = ("보안관", new Color("ffd35c")),
        ["Deputy"] = ("부관", new Color("8cc4ff")),
        ["Outlaw"] = ("무법자", new Color("ff9d8a")),
        ["Renegade"] = ("배신자", new Color("d0a8f5")),
    };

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

    private const string GunArt = "<path d='M6 16 H34 V22 H22 L19 34 H10 L13 22 H6 Z' fill='#5b6472' stroke='#2b2a26' stroke-width='1.500'/><path d='M22 22 q1 6 -4 5' fill='none' stroke='#2b2a26' stroke-width='1.500'/>";

    /// <summary>카드 그림 (40×40).</summary>
    private static readonly Dictionary<string, string> Arts = new()
    {
        ["fire"] = "<path d='M20 3 L24 13 L35 8 L29 18 L38 23 L27 25 L30 36 L20 28 L10 36 L13 25 L2 23 L11 18 L5 8 L16 13 Z' fill='#e4572e'/><circle cx='20' cy='20' r='6' fill='#ffd35c'/>",
        ["missed"] = "<path d='M4 13 H24 a5 5 0 1 0 -5 -5 M4 21 H32 a5 5 0 1 1 -5 5 M4 29 H18 a4 4 0 1 1 -4 4' fill='none' stroke='#5a8fb0' stroke-width='3.500' stroke-linecap='round'/>",
        ["beer"] = "<rect x='8' y='13' width='18' height='22' rx='3' fill='#e8a72c' stroke='#7a5a18' stroke-width='2'/><path d='M26 18 h5 a3 3 0 0 1 3 3 v5 a3 3 0 0 1 -3 3 h-5' fill='none' stroke='#7a5a18' stroke-width='3'/><path d='M7 14 a5 5 0 0 1 5 -7 a6 6 0 0 1 10 0 a4 4 0 0 1 5 7 z' fill='#fff' stroke='#7a5a18'/>",
        ["saloon"] = "<path d='M4 8 H18 L11 20 Z M22 8 H36 L29 20 Z' fill='#c56bb0' stroke='#5b2f52' stroke-width='1.500'/><path d='M11 20 V32 M6 33 H16 M29 20 V32 M24 33 H34' stroke='#5b2f52' stroke-width='2.500'/>",
        ["stage"] = "<path d='M7 10 H33 V25 H7 Z' fill='#a9652f' stroke='#4a2c12' stroke-width='2'/><rect x='14' y='13' width='12' height='7' fill='#ffe9b0'/><circle cx='12' cy='29' r='6' fill='none' stroke='#4a2c12' stroke-width='3'/><circle cx='28' cy='29' r='6' fill='none' stroke='#4a2c12' stroke-width='3'/>",
        ["bank"] = "<path d='M14 12 Q4 22 8 32 Q20 38 32 32 Q36 22 26 12 Z' fill='#cfa863' stroke='#6b4a1c' stroke-width='2'/><path d='M13 6 L17 11 H23 L27 6 L20 8 Z' fill='#cfa863' stroke='#6b4a1c' stroke-width='1.500'/><circle cx='20' cy='24' r='6' fill='#f0b92f' stroke='#8a6200' stroke-width='1.500'/>",
        ["store"] = "<path d='M6 16 H34 V34 H6 Z' fill='#e9d8ae' stroke='#6b4327' stroke-width='2'/><path d='M4 8 H36 L38 17 H2 Z' fill='#d64545' stroke='#6b4327' stroke-width='1.500'/><path d='M12 8 L10 17 H17 L18 8 Z M25 8 L26 17 H33 L31 8 Z' fill='#fff'/><rect x='16' y='22' width='8' height='12' fill='#8a5a3a'/>",
        ["steal"] = "<path d='M10 34 V20 L6 14 l4 -2 4 5 V6 h4 v9 V4 h4 v11 V6 h4 v10 l1 -6 h4 l-2 14 v10 Z' fill='#7a8c55' stroke='#3c4a22' stroke-width='1.500' stroke-linejoin='round'/>",
        ["drop"] = "<ellipse cx='20' cy='31' rx='15' ry='5' fill='#2b2a26'/><rect x='13' y='4' width='13' height='18' rx='2' fill='#fff' stroke='#6d7780' stroke-width='1.500' transform='rotate(14 20 12)'/><path d='M20 20 V28 M16 25 L20 29 L24 25' fill='none' stroke='#d64545' stroke-width='3'/>",
        ["duel"] = "<path d='M6 6 L28 28 M34 6 L12 28' stroke='#8b97a3' stroke-width='4'/><path d='M22 32 L32 22 M8 22 L18 32' stroke='#7a4a2a' stroke-width='4'/><path d='M28 28 L34 34 M12 28 L6 34' stroke='#7a4a2a' stroke-width='5'/>",
        ["raid"] = "<path d='M12 4 Q34 20 12 36' fill='none' stroke='#8a5a2b' stroke-width='3.500'/><path d='M12 4 V36' stroke='#6d7780' stroke-width='1.500'/><path d='M4 20 H32' stroke='#4a2c12' stroke-width='2.500'/><path d='M29 14 L38 20 L29 26 Z' fill='#d64545'/>",
        ["gatling"] = "<path d='M4 11 H26 M4 16 H26 M4 21 H26' stroke='#5b6472' stroke-width='3.500'/><rect x='24' y='8' width='11' height='16' rx='2' fill='#8a5a3a' stroke='#4a2c12' stroke-width='1.500'/><circle cx='24' cy='30' r='7' fill='none' stroke='#4a2c12' stroke-width='3'/><path d='M24 23 V37 M17 30 H31' stroke='#4a2c12' stroke-width='1.500'/>",
        ["barrel"] = "<path d='M11 5 H29 Q36 20 29 35 H11 Q4 20 11 5 Z' fill='#a9652f' stroke='#4a2c12' stroke-width='2'/><path d='M8 13 H32 M8 27 H32' stroke='#5b6472' stroke-width='3'/><path d='M20 5 V35' stroke='#4a2c12'/>",
        ["mustang"] = "<path d='M12 36 V24 L6 22 L5 16 L16 8 L18 3 L22 8 Q34 13 33 36 Z' fill='#9a5f35' stroke='#4a2c12' stroke-width='2'/><path d='M22 8 Q36 12 35 32' fill='none' stroke='#2b2a26' stroke-width='4'/><circle cx='16' cy='15' r='1.800' fill='#2b2a26'/>",
        ["scope"] = "<path d='M4 24 L26 12 L31 21 L9 32 Z' fill='#b8862b' stroke='#4a2c12' stroke-width='2'/><path d='M26 9 L34 5 L39 15 L32 20 Z' fill='#6d7780' stroke='#2b2a26' stroke-width='1.500'/>",
        ["jail"] = "<rect x='5' y='5' width='30' height='30' fill='#4a5058'/><path d='M11 5 V35 M17 5 V35 M23 5 V35 M29 5 V35 M5 12 H35 M5 28 H35' stroke='#b9c2ca' stroke-width='2.500'/>",
        ["dynamite"] = "<g transform='rotate(12 20 24)'><rect x='8' y='14' width='7' height='21' rx='2' fill='#d64545'/><rect x='16.500' y='14' width='7' height='21' rx='2' fill='#c13535'/><rect x='25' y='14' width='7' height='21' rx='2' fill='#d64545'/><rect x='7' y='22' width='26' height='4' fill='#2b2a26'/></g><path d='M23 14 Q24 6 31 7' fill='none' stroke='#2b2a26' stroke-width='2'/><circle cx='33' cy='7' r='4' fill='#ffb02e'/>",
    };

    private static readonly string[] Suits = { "H", "D", "S", "C" };

    private static readonly string[] SuitArts =
    {
        "<path d='M10 18 C-2 10 2 1 10 5 C18 1 22 10 10 18 Z' fill='#c0392b'/>",
        "<path d='M10 1 L18 10 L10 19 L2 10 Z' fill='#c0392b'/>",
        "<path d='M10 1 C22 10 17 17 11 14 L13 19 H7 L9 14 C3 17 -2 10 10 1 Z' fill='#2b2a26'/>",
        "<path d='M10 2 a4 4 0 0 1 3 7 a4 4 0 1 1 -2 5 L13 19 H7 L9 14 a4 4 0 1 1 -2 -5 a4 4 0 0 1 3 -7 Z' fill='#2b2a26'/>",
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
        var face = Face($"target-{seat}", new Vector2(0, 208), can ? new Color("8a3f2f") : Ui.FeltLight, can ? () => Hit(seat) : null, can ? new Color("ff9d8a") : now ? Ui.Gold : null, 14);
        face.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        if (!g.Alive) face.Modulate = new Color(1, 1, 1, 0.45f);
        var box = Fill(face, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }, 10);
        box.AddThemeConstantOverride("separation", 3);
        var head = box.Add(new HBoxContainer());
        var name = head.Add(Ui.Text(Who(seat) + (seat == You ? " (나)" : ""), 23, Ui.Seat(seat).Lightened(0.45f), wrap: false));
        name.ClipText = true;
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var role = g.Role is null ? ("정체 불명", Ui.Soft) : Roles[g.Role];
        head.Add(Ui.Text(g.Alive ? role.Item1 : $"{role.Item1} · 쓰러짐", 21, role.Item2, wrap: false));
        var life = box.Add(new HBoxContainer());
        life.AddThemeConstantOverride("separation", 2);
        for (var i = 0; i < g.MaxHp; i++)
        {
            life.Add(Ui.Picture(Ui.Svg("0 0 20 20", $"<path d='M10 18 C-2 10 2 1 10 5 C18 1 22 10 10 18 Z' fill='{(i < g.Hp ? "#ff5d5d" : "none")}' stroke='#ffb3a8' stroke-width='1.500'/>", 4), 28, 28));
        }

        life.Add(Ui.Text($"  손패 {g.Hand}", 20, wrap: false));
        box.Add(Ui.Text($"사거리 {g.Range}" + (g.Distance > 0 ? $" · 거리 {g.Distance}" : "") + $" · {g.Character.Name}", 18, Ui.Soft, wrap: false)).ClipText = true;
        box.Add(Ui.Text(g.Character.Ability, 17, Ui.Soft));
        if (g.Table.Count > 0)
        {
            var gear = box.Add(new HBoxContainer());
            gear.AddThemeConstantOverride("separation", 4);
            foreach (var card in g.Table) gear.Add(Ui.Picture(Picture(card.Kind, true), 34, 34));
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

    private static Texture2D Picture(string kind, bool plate = false) =>
        Ui.Svg("0 0 40 40", (plate ? "<rect width='40' height='40' rx='7' fill='#f3e6c8'/>" : "") + Arts.GetValueOrDefault(kind, GunArt), 4);

    private Button Card(string id, string kind, string name, string suit, int rank, Action? pressed, bool usable, bool picked)
    {
        var many = _s.Hand.Count > 6;
        var size = many ? new Vector2(88, 128) : new Vector2(104, 148);
        var gear = !Effects.ContainsKey(kind) || kind.StartsWith("gun", StringComparison.Ordinal) || kind is "barrel" or "mustang" or "scope" or "jail" or "dynamite";
        var face = Face(id, size, new Color(picked ? "ffe9a8" : gear ? "d9e4ee" : "f8edd3"), pressed, picked ? Ui.Accent : usable ? Ui.Gold : new Color("9a8a68"), 10, picked || usable ? 5 : 2);
        if (Mine && !usable && !picked) face.Modulate = new Color(1, 1, 1, 0.6f);
        var box = Fill(face, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }, 7);
        box.AddThemeConstantOverride("separation", 2);
        box.Add(Ui.Picture(Picture(kind), 0, many ? 50 : 62));
        box.Add(Ui.Text(name, name.Length > 4 ? 15 : many ? 18 : 21, Ui.Ink, center: true, wrap: false));
        var foot = box.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        foot.AddThemeConstantOverride("separation", 3);
        foot.Add(Ui.Picture(Ui.Svg("0 0 20 20", SuitArts[System.Array.IndexOf(Suits, suit)], 4), 17, 17));
        foot.Add(Ui.Text(rank switch { 11 => "J", 12 => "Q", 13 => "K", 14 => "A", _ => rank.ToString() }, 18, Ui.Ink, wrap: false));
        Quiet(face);
        return face;
    }
}
