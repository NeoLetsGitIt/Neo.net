using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;

namespace NeoBoard;

/// <summary>숫자 타일 러미: 타일을 고르고 놓을 곳을 누른다. 내려놓기 전까지는 이 화면에서만 옮긴다. 최종 판정은 서버(TileRummy.cs).</summary>
public partial class TileRummyView : TableView
{
    private static readonly Color[] Inks = { new("d64545"), new("2563c9"), new("23272e"), new("d98200") };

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
        People(i => $"{_s.Counts[i]}장" + (_s.Opened[i] ? " · 등록" : ""));
        Top.Add(Ui.Text($"더미 {_s.Pool}장", 22, Ui.Soft, center: true));

        var placed = _sets.SelectMany(s => s).ToHashSet();
        var table = Middle.Add(Flow(12));
        table.SizeFlagsVertical = SizeFlags.ExpandFill;
        for (var i = 0; i < _sets.Count; i++)
        {
            var (index, set) = (i, _sets[i]);
            var panel = table.Add(Panel(Ui.FeltLight, 12, 10, Arrange(set) is null ? new Color("ff8f78") : Ui.FeltLight, 3));
            var row = panel.Add(new HBoxContainer());
            row.AddThemeConstantOverride("separation", 4);
            var small = set.Count > 9 ? new Vector2(46, 68) : new Vector2(56, 78);
            foreach (var tile in set) row.Add(Tile(tile, small));
            if (Mine && _picked.Count > 0 && !_picked.All(set.Contains)) row.Add(Drop($"set-{i}", "여기로", () => Move(index)));
        }

        if (Mine && _picked.Count > 0) table.Add(Drop("new-set", "새 세트로", () => Move(_sets.Count)));
        else if (_sets.Count == 0) table.Add(Ui.Text("아직 바닥에 타일이 없습니다", 25, Ui.Soft, wrap: false));

        var hand = Sorted(_s.Hand.Where(t => !placed.Contains(t)));
        var added = _s.Hand.Count - hand.Count;
        var opening = _sets.Where(s => !s.Any(_original.Contains)).Sum(s => Arrange(s)?.Value ?? 0);
        var rack = Bottom.Add(Flow(6));
        foreach (var tile in hand) rack.Add(Tile(tile, hand.Count > 27 ? new Vector2(56, 74) : new Vector2(66, 88)));

        var actions = Bottom.Add(Flow(10));
        if (Mine)
        {
            var play = actions.Add(Ui.Button("내려놓기" + (added > 0 ? $" ({added}장)" : ""), () => Send("play", ("sets", Json()))));
            play.Disabled = added == 0 || _sets.Any(s => Arrange(s) is null) || (!_s.Opened[You] && opening < 30);
            if (_picked.Any(t => placed.Contains(t) && !_original.Contains(t))) actions.Add(Ui.Button("패로 되돌리기", () => Move(-1), plain: true, size: 25));
            if (_moved)
            {
                actions.Add(Ui.Button("처음으로", () =>
                {
                    Reset();
                    Redraw();
                }, plain: true, size: 25));
            }

            if (added == 0) actions.Add(Ui.Button(_s.Pool > 0 ? "한 장 가져가기" : "넘기기", () => Send("draw"), plain: true, size: 25));
        }

        actions.Add(Ui.Button(_byNumber ? "숫자 순서" : "색 순서", () =>
        {
            _byNumber = !_byNumber;
            Redraw();
        }, plain: true, size: 22));
        Hint(!Mine ? WaitingFor() : !_s.Opened[You] ? $"첫 등록: 내 패만으로 30 이상 (지금 {opening})" : "타일을 고른 뒤 놓을 곳을 누르세요 (바닥 타일도)");
    }

    protected override void Auto()
    {
        // 고른 것이 있으면 새 세트로, 내려놓을 수 있으면 내려놓기, 만들 세트가 있으면 타일을 하나씩 누른다
        if (_picked.Count > 0)
        {
            Press("new-set");
            return;
        }

        var free = _s.Hand.Except(_sets.SelectMany(s => s)).ToList();
        var sets = Finds(free);
        var worth = _sets.Where(s => !s.Any(_original.Contains)).Sum(s => Arrange(s)!.Value.Value);
        if (sets.Count > 0 && (_s.Opened[You] || worth + sets.Sum(s => Arrange(s)!.Value.Value) >= 30))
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

        if (!Press("내려놓기") && !Press("한 장 가져가기")) Press("넘기기");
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
        var drop = Face(id, new Vector2(id == "new-set" ? 170 : 96, 78), new Color(Ui.Gold, 0.3f), pressed, Ui.Gold, 10, 3);
        Fill(drop, Ui.Text(text, 23, center: true, wrap: false));
        return drop;
    }

    private Button Tile(int tile, Vector2 size)
    {
        var picked = _picked.Contains(tile);
        var added = !_original.Contains(tile) && !_s.Hand.Except(_sets.SelectMany(s => s)).Contains(tile);
        var face = Face($"tile-{tile}.", size, new Color(picked ? "ffe9a8" : "fffaf0"), Mine ? () =>
        {
            if (!_picked.Remove(tile)) _picked.Add(tile);
            Redraw();
        }
        : null, picked ? Ui.Accent : added ? Ui.Gold : _s.Fresh.Contains(tile) ? new Color("6fc3f7") : new Color("c9b98f"), 9, picked || added || _s.Fresh.Contains(tile) ? 4 : 2);
        if (Joker(tile)) Fill(face, Ui.Picture(Ui.Svg("0 0 40 40", "<path d='M20 5 l4.600 9.700 10.600 1.400 -7.800 7.400 1.900 10.500 -9.300 -5.100 -9.300 5.100 1.900 -10.500 -7.800 -7.400 10.600 -1.400 z' fill='#a03fb5'/>", 4), 0, 0), 6);
        else Fill(face, Ui.Text(Number(tile).ToString(), (int)(size.X * 0.6f), Inks[Hue(tile)], center: true, wrap: false));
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
