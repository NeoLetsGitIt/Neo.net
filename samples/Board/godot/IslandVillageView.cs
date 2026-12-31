using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>섬마을 만들기: 지을 것을 고르면 놓을 수 있는 자리가 반짝이고, 자원은 창에서 바꾼다.</summary>
public partial class IslandVillageView : DuelView
{
    private static readonly string[] Goods = { Texts.Get("island_village.wood"), Texts.Get("island_village.brick"), Texts.Get("island_village.wool"), Texts.Get("island_village.wheat"), Texts.Get("island_village.stone") };

    private IslandVillageState _s = null!;
    private string _mode = "";
    private int[] _drop = new int[5];

    protected override Rect2 Area => new(-500, -470, 1000, 940);

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.IslandVillageState);
        if (first) return;
        if (before.Rolls != _s.Rolls) Sfx.Dice(_s.Turn == You);
        else if (before.Houses.Count != _s.Houses.Count || before.Roads.Count != _s.Roads.Count) Sfx.Tap();
        else if (before.Raccoon != _s.Raccoon) Sfx.Loss(false);
        else if (before.Hand.Sum() < _s.Hand.Sum()) Sfx.Coin();
    }

    protected override string Moment() => $"{_s.Turn}/{_s.Phase}/{_s.Rolls}/{_s.Offer is null}/{_s.Discard}/{Over}/{_s.Houses.Count}/{_s.Roads.Count}";

    protected override void Reset()
    {
        _mode = "";
        _drop = new int[5];
    }

    /// <summary>내 차례다 (답을 기다리는 동안에도).</summary>
    private bool MyTurn => !Over && _s.Turn == You;

    private bool Main => MyTurn && _s.Phase == "main" && _s.Offer is null;

    private bool Raiding => MyTurn && _s.Phase == "raccoon";

    /// <summary>지금 고르는 자리: village · road · town, 없으면 빈 글.</summary>
    private string Building => !MyTurn ? "" : _s.Phase == "village" ? "village" : _s.Phase == "path" || _s.FreeRoads > 0 ? "road" : _mode;

    private List<int> Spots(string mode) => mode switch { "road" => _s.RoadSpots, "village" => _s.VillageSpots, "town" => _s.TownSpots, _ => new List<int>() };

    protected override void Build()
    {
        Board.QueueRedraw();
        People(i => Texts.Get("island_village.score_line", _s.Scores[i], _s.Counts[i], _s.CardCounts[i], _s.Longest == i ? Texts.Get("island_village.tag_longest") : "", _s.Largest == i ? Texts.Get("island_village.tag_largest") : ""));

        var news = Bottom.Add(Flow(14));
        news.CustomMinimumSize = new Vector2(0, 46);
        foreach (var die in _s.Dice) news.Add(Ui.Picture(GameArt.Get($"die-{die}", Ui.Seat(_s.Turn)), 44, 44));
        foreach (var gain in _s.Gains.GroupBy(g => g[0]))
        {
            var one = news.Add(new HBoxContainer());
            one.AddThemeConstantOverride("separation", 4);
            one.Add(Ui.Avatar(gain.Key, size: 40));
            foreach (var g in gain) Good(one, g[1], g[2], 34);
        }

        var hand = Bottom.Add(new HBoxContainer());
        hand.AddThemeConstantOverride("separation", 8);
        for (var g = 0; g < 5; g++)
        {
            var slot = hand.Add(Panel(Colors.White, 18, 8));
            slot.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            if (_s.Hand[g] == 0) slot.Modulate = new Color(1, 1, 1, 0.5f);
            var inner = slot.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
            inner.Add(Ui.Picture(GameArt.Get($"good-{g}"), 46, 46));
            inner.Add(Ui.Text(_s.Hand[g].ToString(), 30, wrap: false));
        }

        if (!Over && _s.Discard > 0)
        {
            Dropping();
            return;
        }

        if (!Over && _s.Offer is { } offer && offer.Asked.Contains(You))
        {
            Answering(offer);
            return;
        }

        if (MyTurn) Actions();
        if (_s.Cards.Count > 0 && !Over)
        {
            var row = Bottom.Add(Flow(8));
            foreach (var card in _s.Cards)
                row.Add(Ui.Button(card.Name + (card.Count > 1 ? $" ×{card.Count}" : ""), ShowCards, plain: !card.Playable, size: 22)).SetMeta("id", $"card-{card.Kind}");
        }

        Hint(Over ? "" : !MyTurn ? WaitingFor()
            : _s.Offer is not null ? Texts.Get("island_village.hint_answers")
            : _s.Phase switch
            {
                "village" => Texts.Get("island_village.hint_village"),
                "path" => Texts.Get("island_village.hint_road"),
                "roll" => Texts.Get("island_village.hint_roll"),
                "discard" => Texts.Get("island_village.hint_discarding"),
                "raccoon" => Texts.Get("island_village.hint_raccoon"),
                _ => _s.FreeRoads > 0 ? Texts.Get("island_village.hint_free_roads", _s.FreeRoads) : _mode != "" ? Texts.Get("island_village.hint_build") : Texts.Get("island_village.hint_main"),
            });
    }

    private static void Good(Container row, int good, int count, float size)
    {
        row.Add(Ui.Picture(GameArt.Get($"good-{good}"), size, size));
        if (count > 1) row.Add(Ui.Text(count.ToString(), 24, wrap: false));
    }

    private static HBoxContainer List(IReadOnlyList<int> goods, float size)
    {
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 2);
        for (var g = 0; g < 5; g++) if (goods[g] > 0) Good(row, g, goods[g], size);
        return row;
    }

    private void Actions()
    {
        if (_s.Offer is not null) Bottom.Add(Ui.Button(Texts.Get("island_village.withdraw"), () => Send("cancel"), plain: true));
        else if (_s.Phase == "roll") Bottom.Add(Ui.Button(Texts.Get("island_village.roll"), () => Send("roll"), size: 32));
        if (!Main || _s.FreeRoads > 0) return;

        var builds = Row();
        builds.AddThemeConstantOverride("separation", 8);
        void Build(string id, string name, int[] cost, bool can, Action pressed)
        {
            var button = Wide(builds, Face(id, new Vector2(0, 92), _mode == id ? Ui.Sun : Colors.White, can ? pressed : null, _mode == id ? Ui.Gold : null, 20));
            var box = Fill(button, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }, 4);
            box.AddThemeConstantOverride("separation", 0);
            box.Add(Ui.Text(name, 25, center: true, wrap: false));
            box.Add(List(cost, 25));
            Quiet(button);
            if (!can) button.Modulate = new Color(1, 1, 1, 0.5f);
        }

        void Mode(string id)
        {
            _mode = _mode == id ? "" : id;
            Sfx.Click();
            Redraw();
        }

        Build("road", Texts.Get("island_village.road"), new[] { 1, 1, 0, 0, 0 }, _s.RoadSpots.Count > 0, () => Mode("road"));
        Build("village", Texts.Get("island_village.village"), new[] { 1, 1, 1, 1, 0 }, _s.VillageSpots.Count > 0, () => Mode("village"));
        Build("town", Texts.Get("island_village.town"), new[] { 0, 0, 0, 2, 3 }, _s.TownSpots.Count > 0, () => Mode("town"));
        Build("card", Texts.Get("island_village.cards"), new[] { 0, 0, 1, 1, 1 }, _s.CanCard, () => Ui.Run(() => Send("card")));

        var row = Row();
        Wide(row, Ui.Button(Texts.Get("island_village.trade"), Trade, plain: true, size: 27));
        Wide(row, Ui.Button(Texts.Get("island_village.end_turn"), () => Send("end"), size: 27));
    }

    private static JsonArray Json(IEnumerable<int> numbers) => new(numbers.Select(n => (JsonNode)n).ToArray());

    /// <summary>자원마다 하나씩 더하고 빼는 단추. 바뀔 때마다 다시 그린다.</summary>
    private void Stepper(Container parent, int[] value, Func<int, int> most, Action changed)
    {
        var row = parent.Add(new HBoxContainer());
        row.AddThemeConstantOverride("separation", 8);
        for (var g = 0; g < 5; g++)
        {
            var good = g;
            var column = row.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            column.AddThemeConstantOverride("separation", 12);
            void Change(int by)
            {
                value[good] += by;
                Sfx.Click();
                changed();
            }

            var more = column.Add(Face($"more-{g}", new Vector2(0, 100), Ui.Lilac, value[g] < most(g) ? () => Change(1) : null, radius: 18));
            var box = Fill(more, new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
            box.AddThemeConstantOverride("separation", 0);
            box.Add(Ui.Picture(GameArt.Get($"good-{g}"), 0, 48));
            box.Add(Ui.Text(value[g].ToString(), 28, center: true, wrap: false));
            Quiet(more);
            if (more.Disabled) more.Modulate = new Color(1, 1, 1, 0.5f);
            var less = column.Add(Face($"less-{g}", new Vector2(0, 52), Colors.White, value[g] > 0 ? () => Change(-1) : null, radius: 16));
            Fill(less, Ui.Text("－", 26, center: true, wrap: false));
        }
    }

    private void Dropping()
    {
        Stepper(Bottom, _drop, g => _drop.Sum() < _s.Discard ? _s.Hand[g] : _drop[g], Redraw);
        Bottom.Add(Ui.Button(Texts.Get("island_village.discard_progress", _drop.Sum(), _s.Discard), () => Send("discard", ("cards", Json(_drop))))).SetMeta("id", "drop");
        Buttons(Bottom).Last().Disabled = _drop.Sum() != _s.Discard;
        Hint(Texts.Get("island_village.hint_discard", _s.Discard), true);
    }

    private static IEnumerable<Button> Buttons(Node parent) => parent.GetChildren().OfType<Button>();

    private void Answering(IslandOffer offer)
    {
        var line = Bottom.Add(Flow(10));
        line.Add(Ui.Text(Texts.Get("island_village.offer_from_native", Who(_s.Turn)), 27, wrap: false));
        line.Add(List(offer.Give, 42));
        line.Add(Ui.Text(Texts.Get("island_village.receive"), 27, wrap: false));
        line.Add(List(offer.Get, 42));
        line.Add(Ui.Text(Texts.Get("island_village.give"), 27, wrap: false));
        var enough = Enumerable.Range(0, 5).All(g => _s.Hand[g] >= offer.Get[g]);
        var row = Row();
        Wide(row, Ui.Button(enough ? Texts.Get("island_village.trade") : Texts.Get("island_village.trade_too_few"), () => Send("answer", ("yes", true)))).Disabled = !enough;
        Wide(row, Ui.Button(Texts.Get("island_village.refuse"), () => Send("answer", ("yes", false)), plain: true));
        Hint("");
    }

    private void Trade()
    {
        var box = Ask(Texts.Get("island_village.trade_title"));
        var (give, get) = (new int[5], new int[5]);
        void Draw()
        {
            box.Clear();
            box.Add(Ui.Text(Texts.Get("island_village.i_give"), 26));
            Stepper(box, give, g => get[g] > 0 ? 0 : _s.Hand[g], Draw);
            box.Add(Ui.Text(Texts.Get("island_village.i_get"), 26));
            Stepper(box, get, g => give[g] > 0 ? 0 : 9, Draw);
            var (gives, gets) = (give.Count(n => n > 0), get.Count(n => n > 0));
            box.Add(Ui.Button(Texts.Get("island_village.ask_all"), () => Answer("offer", ("give", Json(give)), ("get", Json(get))))).Disabled = gives == 0 || gets == 0;
            // 한 가지를 은행 비율만큼 주고 하나를 받을 때는 은행과 바꾼다
            var (g, t) = (Array.FindIndex(give, n => n > 0), Array.FindIndex(get, n => n > 0));
            var bank = gives == 1 && gets == 1 && get[t] == 1 && give[g] == _s.Rates[g] && _s.Bank[t] > 0;
            box.Add(Ui.Button(Texts.Get("island_village.bank_trade"), () => Answer("bank", ("give", g), ("get", t)), plain: true)).Disabled = !bank;
            box.Add(Ui.Text(Texts.Get("island_village.bank_rate", string.Join(", ", Goods.Select((name, i) => Texts.Get("island_village.goods_count", name, _s.Rates[i])))), 22, Ui.Soft));
        }

        Draw();
    }

    private void ShowCards()
    {
        var box = Ask(Texts.Get("island_village.my_cards"));
        foreach (var card in _s.Cards)
        {
            var kind = card.Kind;
            var row = box.Add(new HBoxContainer());
            var text = row.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            text.AddThemeConstantOverride("separation", 0);
            text.Add(Ui.Text(card.Name + (card.Count > 1 ? $" ×{card.Count}" : ""), 28));
            text.Add(Ui.Text(card.About, 22, Ui.Soft));
            if (kind == "treasure") continue;
            var use = row.Add(Ui.Button(Texts.Get("island_village.use"), () => Use(kind), size: 26));
            use.Disabled = !card.Playable;
        }

        box.Add(Ui.Text(Texts.Get("island_village.card_rule"), 21, Ui.Soft));
    }

    private async Task Use(string kind)
    {
        if (kind is not ("harvest" or "gather"))
        {
            await Answer("play", ("card", kind));
            return;
        }

        var box = Ask(kind == "gather" ? Texts.Get("island_village.gather_title") : Texts.Get("island_village.harvest_title"));
        if (kind == "gather")
        {
            for (var g = 0; g < 5; g++)
            {
                var good = g;
                box.Add(Ui.Button(Goods[g], () => Answer("play", ("card", kind), ("kind", good)), plain: true)).Icon = null;
            }

            return;
        }

        var get = new int[5];
        void Draw()
        {
            box.Clear();
            Stepper(box, get, g => get.Sum() < 2 ? _s.Bank[g] : get[g], Draw);
            box.Add(Ui.Button(Texts.Get("island_village.take"), () => Answer("play", ("card", kind), ("get", Json(get.SelectMany((n, g) => Enumerable.Repeat(g, n))))))).Disabled = get.Sum() != 2;
        }

        Draw();
    }

    // ───────── 판 ─────────

    private Vector2 Corner(int corner) => new(_s.Corners[corner][0], _s.Corners[corner][1]);

    private (Vector2 A, Vector2 B) Ends(int edge) => (Corner(_s.Edges[edge][0]), Corner(_s.Edges[edge][1]));

    private Vector2 Center(int land) => new(_s.Lands[land][0], _s.Lands[land][1]);

    private Vector2 Place(string mode, int spot) => mode == "road" ? (Ends(spot).A + Ends(spot).B) / 2 : Corner(spot);

    protected override void Touch(Vector2 at)
    {
        if (Raiding)
        {
            var land = Enumerable.Range(0, _s.Lands.Count).MinBy(h => Center(h).DistanceTo(at));
            if (land != _s.Raccoon && Center(land).DistanceTo(at) < 92) Raid(land);
            return;
        }

        var mode = Building;
        var spots = Spots(mode);
        if (spots.Count == 0) return;
        var spot = spots.MinBy(i => Place(mode, i).DistanceTo(at));
        if (Place(mode, spot).DistanceTo(at) < 48) Ui.Run(() => Send(mode, ("at", spot)));
    }

    private void Raid(int land)
    {
        var victims = _s.Victims.Where(v => v[0] == land).Select(v => v[1]).ToList();
        if (victims.Count < 2)
        {
            Ui.Run(() => Send("raccoon", ("land", land)));
            return;
        }

        var box = Ask(Texts.Get("island_village.victim_title"));
        foreach (var seat in victims)
            box.Add(Ui.Button(Texts.Get("island_village.victim_line", Who(seat), _s.Counts[seat]), () => Answer("raccoon", ("land", land), ("from", seat)), plain: true)).SetMeta("id", "victim");
    }

    protected override void Auto()
    {
        if (_s.Discard > 0)
        {
            if (!Press("drop")) Press("more-");
        }
        else if (_s.Offer is not null)
        {
            if (Random.Shared.Next(2) == 0 || !Press(Texts.Get("island_village.trade"))) Press(Texts.Get("island_village.refuse"));
        }
        else if (Raiding)
        {
            if (Press("victim")) return;
            var land = Random.Shared.Next(_s.Lands.Count);
            if (land != _s.Raccoon) TapBoard(Center(land));
        }
        else if (Spots(Building) is { Count: > 0 } spots) TapBoard(Place(Building, spots[Random.Shared.Next(spots.Count)]));
        else if (_s.Phase == "roll") Press(Texts.Get("common.die"));
        else if (_s.TownSpots.Count > 0) Press("town");
        else if (_s.VillageSpots.Count > 0) Press("village");
        else if (_s.RoadSpots.Count > 0 && Random.Shared.Next(3) > 0) Press("road");
        else if (_s.CanCard) Press("card");
        else Press(Texts.Get("island_village.end_turn"));
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_s is not null && (Raiding || Building != "")) Board.QueueRedraw(); // 놓을 자리가 반짝인다
    }

    protected override void Paint()
    {
        Board.DrawStyleBox(Ui.Box(new Color("5cc0ee"), 40), Area);
        foreach (var port in _s.Ports)
        {
            var (a, b) = Ends(port[0]);
            var at = (a + b) / 2 * 1.14f;
            Board.DrawLine(a, at, new Color("a8652d"), 8, true);
            Board.DrawLine(b, at, new Color("a8652d"), 8, true);
            Board.DrawCircle(at, 33, new Color("a8652d"));
            Board.DrawCircle(at, 29, new Color("fff6e0"));
            if (port[1] >= 0) Picture(GameArt.Get($"good-{port[1]}"), at + new Vector2(0, -10), 34);
            Write(port[1] >= 0 ? "2:1" : "3:1", at + new Vector2(0, port[1] >= 0 ? 16 : 0), port[1] >= 0 ? 19 : 25, Ui.Ink);
        }

        var pulse = 0.75f + (float)Math.Sin(Session.Now / 180) * 0.25f;
        for (var land = 0; land < _s.Lands.Count; land++)
        {
            var (at, good, number) = (Center(land), _s.Lands[land][2], _s.Lands[land][3]);
            Board.DrawTextureRect(GameArt.Get($"land-{(good < 0 ? 5 : good)}", pixels: 300), new Rect2(at - new Vector2(87, 100), 174, 200), false);
            if (number > 0)
            {
                Board.DrawCircle(at + new Vector2(0, 22), 31, new Color("d9b98a"));
                Board.DrawCircle(at + new Vector2(0, 22), 28, new Color("fffaf0"));
                Write(number.ToString(), at + new Vector2(0, 22), 35, number is 6 or 8 ? Ui.Bad : Ui.Ink);
            }

            if (land == _s.Raccoon) Picture(GameArt.Get("raccoon"), at + new Vector2(0, 20), 80);
            else if (Raiding) Ring(at + new Vector2(0, 22), 38, new Color(Ui.Gold, pulse), 8);
        }

        foreach (var road in _s.Roads)
        {
            var (a, b) = Ends(road[0]);
            Thick(a, b, Colors.White, 25);
            Thick(a, b, Ui.Seat(road[1]), 16);
        }

        foreach (var house in _s.Houses)
        {
            var (at, town) = (Corner(house[0]), house[2] == 2);
            Board.DrawCircle(at, town ? 38 : 31, Colors.White);
            Picture(GameArt.Get($"house-{house[2]}", Ui.Seat(house[1])), at + new Vector2(0, -3), town ? 66 : 56);
        }

        var mode = Building;
        foreach (var spot in Spots(mode))
        {
            if (mode == "road")
            {
                var (a, b) = Ends(spot);
                Thick(a.Lerp(b, 0.2f), a.Lerp(b, 0.8f), new Color(Ui.Seat(You), pulse), 15);
            }
            else if (mode == "town") Ring(Corner(spot), 42, new Color(Ui.Gold, pulse), 9);
            else
            {
                Board.DrawCircle(Corner(spot), 22, new Color(Colors.White, pulse));
                Ring(Corner(spot), 22, new Color(Ui.Seat(You), pulse), 7);
            }
        }
    }

    private void Thick(Vector2 a, Vector2 b, Color color, float width)
    {
        Board.DrawLine(a, b, color, width, true);
        if (color.A < 1) return;
        Board.DrawCircle(a, width / 2, color);
        Board.DrawCircle(b, width / 2, color);
    }
}
