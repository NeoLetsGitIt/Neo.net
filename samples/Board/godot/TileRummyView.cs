using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;

namespace NeoBoard;

/// <summary>숫자 타일 러미: 타일을 고르고 놓을 곳을 누른다. 내려놓기 전까지는 이 화면에서만 옮긴다. 최종 판정은 서버(TileRummy.cs).</summary>
public partial class TileRummyView : TableView
{
    private static readonly Color[] Inks = { new("e8344e"), new("2f72dc"), new("4a3350"), new("e07b00") };

    private readonly HashSet<int> _picked = new();
    private TileRummyState _s = null!;
    private List<List<int>> _sets = new();
    private HashSet<int> _original = new();
    private bool _byNumber;
    private bool _moved;

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.TileRummyState);
        if (first) return;
        if (before.Pool != _s.Pool) Sfx.Flip();
        else if (before.Table.Sum(t => t.Count) != _s.Table.Sum(t => t.Count)) Sfx.Tap();
    }

    /// <summary>바닥 · 손패 · 차례가 바뀔 때만 옮기던 것을 버린다 (접속 알림 같은 다른 변화에는 그대로).</summary>
    protected override string Moment() => $"{Mine}/{_s.Turn}/{string.Join("|", _s.Table.Select(t => string.Join(",", t)))}/{string.Join(",", _s.Hand)}";

    protected override void Reset()
    {
        _sets = _s.Table.Select(t => t.ToList()).ToList();
        _original = _s.Table.SelectMany(t => t).ToHashSet();
        _picked.Clear();
        _moved = false;
    }

    protected override void Build()
    {
        People(i => Texts.Get("tile_rummy.hand_count_tag", _s.Counts[i], _s.Opened[i] ? Texts.Get("tile_rummy.melded_tag") : ""));
        Top.Add(Ui.Text(Texts.Get("common.pile", _s.Pool), 22, Ui.Soft, center: true));

        var placed = _sets.SelectMany(s => s).ToHashSet();
        var mat = Middle.Add(Panel(new Color("d9f5e4"), 28, 14, new Color("c0ead2"), 3));
        mat.SizeFlagsVertical = SizeFlags.ExpandFill;
        var table = mat.Add(Flow(12));
        for (var i = 0; i < _sets.Count; i++)
        {
            var (index, set) = (i, _sets[i]);
            var panel = table.Add(Panel(Arrange(set) is null ? new Color("ffc4cd") : Colors.White, 20, 8, Arrange(set) is null ? Ui.Accent : Colors.White, 3));
            var row = panel.Add(new HBoxContainer());
            row.AddThemeConstantOverride("separation", 4);
            var small = set.Count > 9 ? new Vector2(46, 68) : new Vector2(56, 78);
            foreach (var tile in set) row.Add(Tile(tile, small));
            if (Mine && _picked.Count > 0 && !_picked.All(set.Contains)) row.Add(Drop($"set-{i}", Texts.Get("tile_rummy.here"), () => Move(index)));
        }

        if (Mine && _picked.Count > 0) table.Add(Drop("new-set", Texts.Get("tile_rummy.new_set"), () => Move(_sets.Count)));
        else if (_sets.Count == 0)
        {
            var empty = table.Add(new VBoxContainer());
            empty.Add(Ui.Picture(GameArt.Get("penguin-sleep"), 0, 130));
            empty.Add(Ui.Text(Texts.Get("tile_rummy.table_empty"), 25, new Color("33694c"), wrap: false));
        }

        var hand = Sorted(_s.Hand.Where(t => !placed.Contains(t)));
        var added = _s.Hand.Count - hand.Count;
        var opening = _sets.Where(s => !s.Any(_original.Contains)).Sum(s => Arrange(s)?.Value ?? 0);
        var wood = Bottom.Add(new PanelContainer());
        wood.AddThemeStyleboxOverride("panel", Ui.Lift(Ui.Box(new Color("ecb06d"), 26, 12, new Color("f7cc98"), 4), new Color("a9682c"), 8));
        var rack = wood.Add(Flow(5));
        foreach (var tile in hand) rack.Add(Tile(tile, hand.Count > 27 ? new Vector2(56, 74) : new Vector2(66, 88)));

        var actions = Bottom.Add(Flow(10));
        if (Mine)
        {
            var play = actions.Add(Ui.Button(Texts.Get("tile_rummy.play_with", added > 0 ? Texts.Get("tile_rummy.count_mark", added) : ""), () => Send("play", ("sets", Json()))));
            play.Disabled = added == 0 || _sets.Any(s => Arrange(s) is null) || (!_s.Opened[You] && opening < _s.FirstMeld);
            if (_picked.Any(t => placed.Contains(t) && !_original.Contains(t))) actions.Add(Ui.Button(Texts.Get("tile_rummy.take_back"), () => Move(-1), plain: true, size: 25));
            if (_moved)
            {
                actions.Add(Ui.Button(Texts.Get("tile_rummy.reset"), () =>
                {
                    Reset();
                    Redraw();
                }, plain: true, size: 25));
            }

            if (added == 0) actions.Add(Ui.Button(_s.Pool > 0 ? Texts.Get("tile_rummy.draw_one") : Texts.Get("common.pass"), () => Send("draw"), plain: true, size: 25));
        }

        actions.Add(Ui.Button(_byNumber ? Texts.Get("tile_rummy.by_number") : Texts.Get("tile_rummy.by_color"), () =>
        {
            _byNumber = !_byNumber;
            Redraw();
        }, plain: true, size: 22));
        Hint(!Mine ? WaitingFor() : !_s.Opened[You] ? Texts.Get("tile_rummy.hint_meld", _s.FirstMeld, opening) : Texts.Get("tile_rummy.hint_place_native"));
    }

    protected override void Auto()
    {
        // 고른 것이 있으면 새 세트로, 내려놓을 수 있으면 내려놓기, 만들 세트가 있으면 타일을 하나씩 누른다
        if (_picked.Count > 0)
        {
            Press("new-set");
            return;
        }

        if (_sets.Any(s => Arrange(s) is null))
        {
            Press(Texts.Get("tile_rummy.reset")); // 느린 기기에서 누르기 하나가 빠졌다
            return;
        }

        var free = _s.Hand.Except(_sets.SelectMany(s => s)).ToList();
        var sets = Finds(free);
        var worth = _sets.Where(s => !s.Any(_original.Contains)).Sum(s => Arrange(s)!.Value.Value);
        if (sets.Count > 0 && (_s.Opened[You] || worth + sets.Sum(s => Arrange(s)!.Value.Value) >= _s.FirstMeld))
        {
            foreach (var tile in sets[0]) Press($"tile-{tile}.");
            return;
        }

        if (_s.Opened[You])
        {
            foreach (var tile in free)
            {
                var at = _sets.FindIndex(s => Arrange(s.Append(tile).ToList()) is not null);
                if (at < 0) continue;
                Press($"tile-{tile}.");
                Press($"set-{at}");
                return;
            }
        }

        if (!Press(Texts.Get("tile_rummy.play")) && !Press(Texts.Get("tile_rummy.draw_one"))) Press(Texts.Get("common.pass"));
    }

    /// <summary>손패에서 겹치지 않는 세트들 (조커는 쓰지 않는다).</summary>
    private static List<List<int>> Finds(List<int> hand)
    {
        var left = hand.Where(t => !Joker(t)).ToList();
        var found = new List<List<int>>();
        void Take(List<int> set)
        {
            found.Add(set);
            left = left.Except(set).ToList();
        }

        foreach (var number in Enumerable.Range(1, 13).Reverse())
        {
            var group = left.Where(t => Number(t) == number).GroupBy(Hue).Select(g => g.First()).ToList();
            if (group.Count >= 3) Take(group);
        }

        for (var hue = 0; hue < 4; hue++)
        {
            for (var from = 1; from <= 11; from++)
            {
                var run = Enumerable.Range(from, 14 - from).Select(n => left.Where(t => Hue(t) == hue && Number(t) == n).Select(t => (int?)t).FirstOrDefault())
                    .TakeWhile(t => t is not null).Select(t => t!.Value).ToList();
                if (run.Count >= 3) Take(run);
            }
        }

        return found;
    }

    private static bool Joker(int tile) => tile >= 104;

    private static int Number(int tile) => tile % 13 + 1;

    private static int Hue(int tile) => tile / 26;

    private JsonArray Json() => new(_sets.Select(s => (JsonNode?)new JsonArray(s.Select(t => (JsonNode?)t).ToArray())).ToArray());

    private List<int> Sorted(IEnumerable<int> tiles) =>
        tiles.OrderBy(t => Joker(t) ? 9999 : _byNumber ? Number(t) * 100 + Hue(t) : Hue(t) * 100 + Number(t)).ThenBy(t => t).ToList();

    /// <summary>고른 타일을 옮긴다: 세트 번호(맨 끝이면 새 세트), -1 이면 내 패로.</summary>
    private void Move(int target)
    {
        var moving = target < 0 ? _picked.Where(t => !_original.Contains(t)).ToList() : _picked.ToList();
        for (var i = 0; i < _sets.Count; i++) _sets[i] = _sets[i].Except(moving).ToList();
        if (target == _sets.Count) _sets.Add(moving);
        else if (target >= 0) _sets[target].AddRange(moving);
        _sets = _sets.Where(s => s.Count > 0).Select(s => Arrange(s)?.Tiles ?? Sorted(s)).ToList();
        _picked.Clear();
        _moved = true;
        Sfx.Tap();
        Redraw();
    }

    private Button Drop(string id, string text, Action pressed)
    {
        var drop = Face(id, new Vector2(id == "new-set" ? 170 : 96, 78), Colors.White, pressed, Ui.Accent, 18, 4);
        Fill(drop, Ui.Text(text, 24, Ui.Bad, center: true, wrap: false));
        return drop;
    }

    private Button Tile(int tile, Vector2 size)
    {
        var picked = _picked.Contains(tile);
        var added = !_original.Contains(tile) && !_s.Hand.Except(_sets.SelectMany(s => s)).Contains(tile);
        var face = Face($"tile-{tile}.", size, Colors.Transparent, Mine ? () =>
        {
            if (!_picked.Remove(tile)) _picked.Add(tile);
            Redraw();
        }
        : null, picked ? Ui.Accent : added ? new Color("3d9be8") : _s.Fresh.Contains(tile) ? Ui.Gold : null, 16, 4);
        Fill(face, Ui.Picture(Joker(tile) ? GameArt.Get("rummy-joker") : GameArt.Get("rummy-tile", Inks[Hue(tile)]), 0, 0), picked ? 0 : 1);
        if (picked) face.Modulate = new Color("fff0b8");
        if (!Joker(tile)) Fill(face, Ui.Text(Number(tile).ToString(), (int)(size.X * 0.6f), Inks[Hue(tile)], center: true, wrap: false)).OffsetBottom = -size.Y * 0.2f;
        return face;
    }

    /// <summary>유효한 세트면 놓을 순서와 합계, 아니면 null.</summary>
    private static (List<int> Tiles, int Value)? Arrange(List<int> tiles)
    {
        if (tiles.Count is < 3 or > 13) return null;
        var jokers = new Queue<int>(tiles.Where(Joker));
        var plain = tiles.Where(t => !Joker(t)).OrderBy(Number).ToList();
        if (plain.Count == 0) return null;
        (List<int>, int Value)? group = tiles.Count <= 4 && plain.All(t => Number(t) == Number(plain[0])) && plain.Select(Hue).Distinct().Count() == plain.Count
            ? (tiles, Number(plain[0]) * tiles.Count) : null;

        (List<int>, int Value)? run = null;
        if (plain.All(t => Hue(t) == Hue(plain[0])) && plain.Select(Number).Distinct().Count() == plain.Count)
        {
            var (low, high) = (Number(plain[0]), Number(plain[^1]));
            var spare = jokers.Count - (high - low + 1 - plain.Count);
            low -= spare - Math.Min(spare, 13 - high);
            if (spare >= 0 && low >= 1)
            {
                var numbers = Enumerable.Range(low, tiles.Count).ToList();
                run = (numbers.Select(n => plain.Where(t => Number(t) == n).Select(t => (int?)t).FirstOrDefault() ?? jokers.Dequeue()).ToList(), numbers.Sum());
            }
        }

        return run is null || group?.Value > run.Value.Value ? group : run;
    }
}
