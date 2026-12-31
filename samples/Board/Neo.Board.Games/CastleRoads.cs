namespace Neo.Board.Games;

/// <summary>
/// 타일 종류. 변은 북 0 · 동 1 · 남 2 · 서 3. 들판은 변을 둘로 나눈 반쪽 0–7 (북쪽 왼편부터 시계 방향)로 적고, 닿아 있는 도시 번호를 함께 둔다.
/// 특징(feature) 번호는 도시 → 길 → 들판 → 수도원 순서 — 클라이언트의 그림과 말 놓기가 같은 번호를 쓴다.
/// </summary>
public sealed record RoadTile(string Id, int Count, int[][] Cities, int[][] Roads, int[][] Fields, int[][] FieldCities, bool Shield = false, bool Monastery = false)
{
    public int FeatureCount => Cities.Length + Roads.Length + Fields.Length + (Monastery ? 1 : 0);

    public char Edge(int side) => Cities.Any(c => c.Contains(side)) ? 'C' : Roads.Any(r => r.Contains(side)) ? 'R' : 'F';
}

public sealed class PlacedTile
{
    public int Kind;
    public int X;
    public int Y;
    public int Rot;
}

public sealed class Follower
{
    public int Seat;
    public int Tile;
    public int Feature;
}

public sealed class CastleRoadsState : GameState
{
    public List<int> Deck = [];
    public List<PlacedTile> Board = [];
    public List<Follower> Followers = [];
    public int[] Scores = [];
    public int Turn;

    /// <summary>놓아야 할 타일 종류. 놓은 뒤 말을 고르는 동안은 -1.</summary>
    public int Current = -1;
}

/// <summary>성과 길: 타일을 이어 도시 · 길 · 수도원 · 들판을 키운다. 완성하면 도시 2점/장(방패 +2) · 길 1점/장 · 수도원 9점, 끝나면 미완성과 들판(완성 도시마다 3점).</summary>
public sealed class CastleRoads : BoardGame<CastleRoadsState>
{
    private static readonly CastleRoadsRules Rules = BoardRules.Current.CastleRoads;

    private static readonly (int X, int Y)[] Sides = [(0, -1), (1, 0), (0, 1), (-1, 0)];

    /// <summary>타일 24종 72장. 첫 항목이 시작 타일.</summary>
    public static IReadOnlyList<RoadTile> Kinds { get; } =
    [
        new("D", 4, [[0]], [[1, 3]], [[2, 7], [3, 4, 5, 6]], [[0], []]),
        new("A", 2, [], [[2]], [[0, 1, 2, 3, 4, 5, 6, 7]], [[]], Monastery: true),
        new("B", 4, [], [], [[0, 1, 2, 3, 4, 5, 6, 7]], [[]], Monastery: true),
        new("C", 1, [[0, 1, 2, 3]], [], [], [], Shield: true),
        new("E", 5, [[0]], [], [[2, 3, 4, 5, 6, 7]], [[0]]),
        new("F", 2, [[1, 3]], [], [[0, 1], [4, 5]], [[0], [0]], Shield: true),
        new("G", 1, [[0, 2]], [], [[2, 3], [6, 7]], [[0], [0]]),
        new("H", 3, [[1], [3]], [], [[0, 1, 4, 5]], [[0, 1]]),
        new("I", 2, [[0], [1]], [], [[4, 5, 6, 7]], [[0, 1]]),
        new("J", 3, [[0]], [[1, 2]], [[2, 5, 6, 7], [3, 4]], [[0], []]),
        new("K", 3, [[0]], [[2, 3]], [[2, 3, 4, 7], [5, 6]], [[0], []]),
        new("L", 3, [[0]], [[1], [2], [3]], [[2, 7], [3, 4], [5, 6]], [[0], [], []]),
        new("M", 2, [[0, 3]], [], [[2, 3, 4, 5]], [[0]], Shield: true),
        new("N", 3, [[0, 3]], [], [[2, 3, 4, 5]], [[0]]),
        new("O", 2, [[0, 3]], [[1, 2]], [[2, 5], [3, 4]], [[0], []], Shield: true),
        new("P", 3, [[0, 3]], [[1, 2]], [[2, 5], [3, 4]], [[0], []]),
        new("Q", 1, [[0, 1, 3]], [], [[4, 5]], [[0]], Shield: true),
        new("R", 3, [[0, 1, 3]], [], [[4, 5]], [[0]]),
        new("S", 2, [[0, 1, 3]], [[2]], [[4], [5]], [[0], [0]], Shield: true),
        new("T", 1, [[0, 1, 3]], [[2]], [[4], [5]], [[0], [0]]),
        new("U", 8, [], [[0, 2]], [[1, 2, 3, 4], [0, 5, 6, 7]], [[], []]),
        new("V", 9, [], [[2, 3]], [[5, 6], [0, 1, 2, 3, 4, 7]], [[], []]),
        new("W", 4, [], [[1], [2], [3]], [[0, 1, 2, 7], [3, 4], [5, 6]], [[], [], []]),
        new("X", 1, [], [[0], [1], [2], [3]], [[1, 2], [3, 4], [5, 6], [7, 0]], [[], [], [], []]),
    ];

    public override GameInfo Info { get; } = new("castle-roads", BoardText.Get("castle_roads.name"), BoardText.Get("castle_roads.summary"), 2, 5, false);

    protected override IReadOnlyList<int> Turn(CastleRoadsState s) => [s.Turn];

    protected override void Setup(CastleRoadsState s, GameContext ctx)
    {
        s.Deck = ctx.Rng.Shuffled(Kinds.SelectMany((k, i) => Enumerable.Repeat(i, i == 0 ? k.Count - 1 : k.Count)));
        s.Board = [new PlacedTile { Kind = 0 }];
        s.Scores = new int[s.Players];
        s.Turn = ctx.Rng.Next(s.Players);
        DrawTile(s);
    }

    private static char Edge(PlacedTile t, int side) => Kinds[t.Kind].Edge((side - t.Rot + 4) % 4);

    private static PlacedTile? At(CastleRoadsState s, int x, int y) => s.Board.Find(t => t.X == x && t.Y == y);

    public static bool Fits(CastleRoadsState s, PlacedTile tile)
    {
        if (At(s, tile.X, tile.Y) is not null) return false;
        var touching = false;
        for (var side = 0; side < 4; side++)
        {
            if (At(s, tile.X + Sides[side].X, tile.Y + Sides[side].Y) is not { } next) continue;
            if (Edge(next, (side + 2) % 4) != Edge(tile, side)) return false;
            touching = true;
        }

        return touching;
    }

    public static List<PlacedTile> Placements(CastleRoadsState s, int kind)
        => [.. s.Board.SelectMany(t => Sides.Select(d => (X: t.X + d.X, Y: t.Y + d.Y))).Distinct()
            .SelectMany(p => Enumerable.Range(0, 4).Select(rot => new PlacedTile { Kind = kind, X = p.X, Y = p.Y, Rot = rot }))
            .Where(t => Fits(s, t))];

    private static void DrawTile(CastleRoadsState s)
    {
        while (s.Deck.Count > 0)
        {
            s.Current = s.Deck.Pop();
            if (Placements(s, s.Current).Count > 0) return;
            s.Say(BoardText.Get("castle_roads.tile_skipped"));
        }

        s.Current = -1;
        FinalScore(s);
    }

    protected override string? Play(CastleRoadsState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        switch (a.Type)
        {
            case "place":
                if (s.Current < 0) return BoardText.Get("castle_roads.already_placed");
                var tile = new PlacedTile { Kind = s.Current, X = a.Need("x"), Y = a.Need("y"), Rot = a.Need("rot") };
                if (tile.Rot is < 0 or > 3 || !Fits(s, tile)) return BoardText.Get("castle_roads.not_fit");
                Place(s, seat, tile);
                return null;
            case "follower":
                if (s.Current >= 0) return BoardText.Get("castle_roads.place_first");
                var feature = a.Need("feature");
                if (!FollowerSpots(s, seat).Contains(feature)) return BoardText.Get("castle_roads.no_follower_here");
                s.Followers.Add(new Follower { Seat = seat, Tile = s.Board.Count - 1, Feature = feature });
                EndTurn(s);
                return null;
            case "skip":
                if (s.Current >= 0) return BoardText.Get("castle_roads.place_first");
                EndTurn(s);
                return null;
            default: return BoardText.Get("common.unknown_action");
        }
    }

    private static void Place(CastleRoadsState s, int seat, PlacedTile tile)
    {
        s.Board.Add(tile);
        s.Current = -1;
        if (FollowerSpots(s, seat).Count == 0) EndTurn(s);
    }

    /// <summary>방금 놓은 타일에서 말을 놓을 수 있는 특징 — 이어진 곳에 아무 말도 없어야 한다.</summary>
    public static List<int> FollowerSpots(CastleRoadsState s, int seat)
    {
        if (s.Current >= 0 || s.Followers.Count(f => f.Seat == seat) >= Rules.Followers) return [];
        var map = new FeatureMap(s.Board);
        var last = s.Board.Count - 1;
        var taken = s.Followers.Select(f => map.Root(f.Tile, f.Feature)).ToHashSet();
        return [.. Enumerable.Range(0, Kinds[s.Board[last].Kind].FeatureCount).Where(f => !taken.Contains(map.Root(last, f)))];
    }

    private static void EndTurn(CastleRoadsState s)
    {
        var map = new FeatureMap(s.Board);
        var last = s.Board[^1];
        foreach (var region in map.Regions.Where(r => r.Closed && r.Kind != 'F'
                     && (r.Tiles.Contains(s.Board.Count - 1) || (r.Kind == 'M' && Near(s.Board[r.Tiles.First()], last)))))
        {
            Award(s, region, region.Kind switch
            {
                'C' => (region.Tiles.Count + region.Shields) * Rules.CityTile,
                'R' => region.Tiles.Count,
                _ => Rules.Monastery,
            }, region.Kind switch { 'C' => BoardText.Get("castle_roads.city_done"), 'R' => BoardText.Get("castle_roads.road_done"), _ => BoardText.Get("castle_roads.monastery_done") });
        }

        s.Turn = (s.Turn + 1) % s.Players;
        DrawTile(s);
    }

    private static bool Near(PlacedTile a, PlacedTile b) => Math.Abs(a.X - b.X) <= 1 && Math.Abs(a.Y - b.Y) <= 1;

    /// <summary>말이 가장 많은 사람(동수면 모두)이 점수를 얻고, 그 말들은 돌아간다.</summary>
    private static void Award(CastleRoadsState s, FeatureRegion region, int points, string reason)
    {
        var mine = s.Followers.Where(f => region.Members.Contains((f.Tile, f.Feature))).ToList();
        if (mine.Count == 0) return;
        var counts = mine.GroupBy(f => f.Seat).ToDictionary(g => g.Key, g => g.Count());
        if (points > 0)
        {
            foreach (var seat in counts.Where(c => c.Value == counts.Values.Max()).Select(c => c.Key))
            {
                s.Scores[seat] += points;
                s.Say(BoardText.Get("castle_roads.scored", s.Names[seat], reason, points));
            }
        }

        s.Followers.RemoveAll(mine.Contains);
    }

    private static void FinalScore(CastleRoadsState s)
    {
        var map = new FeatureMap(s.Board);
        foreach (var region in map.Regions)
        {
            var points = region.Kind switch
            {
                'C' => region.Tiles.Count + region.Shields,
                'R' => region.Tiles.Count,
                'M' => s.Board.Count(t => Near(t, s.Board[region.Tiles.First()])),
                _ => region.Cities.Count(c => map.Regions[c].Closed) * Rules.FieldCity,
            };
            Award(s, region, points, region.Kind switch { 'C' => BoardText.Get("castle_roads.city_open"), 'R' => BoardText.Get("castle_roads.road_open"), 'M' => BoardText.Get("castle_roads.monastery_open"), _ => BoardText.Get("castle_roads.field") });
        }

        s.FinishByScore([.. s.Scores]);
    }

    protected override void Auto(CastleRoadsState s, int seat, GameContext ctx)
    {
        if (s.Current >= 0) { Place(s, seat, ctx.Rng.Pick(Placements(s, s.Current))); return; }
        var kind = Kinds[s.Board[^1].Kind];
        var fields = kind.Cities.Length + kind.Roads.Length;
        var spots = FollowerSpots(s, seat).Where(f => f < fields || f >= fields + kind.Fields.Length).ToList();
        if (spots.Count > 0 && ctx.Rng.Next(3) > 0) s.Followers.Add(new Follower { Seat = seat, Tile = s.Board.Count - 1, Feature = ctx.Rng.Pick(spots) });
        EndTurn(s);
    }

    protected override object Show(CastleRoadsState s, int seat) => new
    {
        board = s.Board.Select(t => new object[] { Kinds[t.Kind].Id, t.X, t.Y, t.Rot }),
        followers = s.Followers.Select(f => new[] { f.Seat, f.Tile, f.Feature }),
        current = s.Current < 0 ? null : Kinds[s.Current].Id,
        placements = seat == s.Turn && s.Current >= 0 ? Placements(s, s.Current).Select(p => new[] { p.X, p.Y, p.Rot }).ToArray() : [],
        spots = seat == s.Turn && s.Current < 0 && s.Result is null ? FollowerSpots(s, seat) : [],
        left = Enumerable.Range(0, s.Players).Select(i => Rules.Followers - s.Followers.Count(f => f.Seat == i)),
        scores = s.Scores,
        deck = s.Deck.Count,
        turn = s.Turn,
    };
}

/// <summary>이어진 특징 하나 (도시 C · 길 R · 들판 F · 수도원 M).</summary>
public sealed class FeatureRegion
{
    public char Kind;
    public bool Closed = true;
    public int Shields;
    public HashSet<int> Tiles = [];
    public HashSet<(int Tile, int Feature)> Members = [];

    /// <summary>들판에 닿은 도시들의 구역 번호.</summary>
    public HashSet<int> Cities = [];
}

/// <summary>놓인 타일들에서 이어진 특징을 다시 계산한다 (72장이라 매번 새로 해도 충분히 빠르다).</summary>
public sealed class FeatureMap
{
    private readonly int[] _parent;
    private readonly int[] _offset;
    private readonly Dictionary<int, int> _region = [];

    public List<FeatureRegion> Regions { get; } = [];

    public FeatureMap(List<PlacedTile> board)
    {
        _offset = new int[board.Count + 1];
        for (var i = 0; i < board.Count; i++) _offset[i + 1] = _offset[i] + CastleRoads.Kinds[board[i].Kind].FeatureCount;
        _parent = [.. Enumerable.Range(0, _offset[^1])];

        var at = board.Select((t, i) => (t, i)).ToDictionary(p => (p.t.X, p.t.Y), p => p.i);
        var open = new HashSet<int>();
        (int X, int Y)[] sides = [(0, -1), (1, 0), (0, 1), (-1, 0)];
        for (var i = 0; i < board.Count; i++)
        {
            for (var side = 0; side < 4; side++)
            {
                var has = at.TryGetValue((board[i].X + sides[side].X, board[i].Y + sides[side].Y), out var j);
                if (EdgeFeature(board[i], side) is { } mine)
                {
                    if (has) Union(_offset[i] + mine, _offset[j] + EdgeFeature(board[j], (side + 2) % 4)!.Value);
                    else open.Add(_offset[i] + mine);
                }

                if (!has) continue;
                for (var half = 0; half < 2; half++)
                {
                    // 북쪽 왼편(0) ↔ 이웃 남쪽 왼편(5), 북쪽 오른편(1) ↔ 남쪽 오른편(4)
                    if (HalfFeature(board[i], side * 2 + half) is { } field && HalfFeature(board[j], ((side + 2) % 4) * 2 + 1 - half) is { } other)
                        Union(_offset[i] + field, _offset[j] + other);
                }
            }
        }

        for (var i = 0; i < board.Count; i++)
        {
            var kind = CastleRoads.Kinds[board[i].Kind];
            for (var f = 0; f < kind.FeatureCount; f++)
            {
                var region = Regions[RegionOf(i, f)];
                region.Kind = f < kind.Cities.Length ? 'C' : f < kind.Cities.Length + kind.Roads.Length ? 'R' : f < kind.Cities.Length + kind.Roads.Length + kind.Fields.Length ? 'F' : 'M';
                region.Tiles.Add(i);
                region.Members.Add((i, f));
                if (open.Contains(_offset[i] + f)) region.Closed = false;
                if (region.Kind == 'C' && kind.Shield) region.Shields++;
                if (region.Kind == 'M') region.Closed = Enumerable.Range(-1, 3).All(dx => Enumerable.Range(-1, 3).All(dy => at.ContainsKey((board[i].X + dx, board[i].Y + dy))));
                if (region.Kind != 'F') continue;
                foreach (var city in kind.FieldCities[f - kind.Cities.Length - kind.Roads.Length]) region.Cities.Add(RegionOf(i, city));
            }
        }
    }

    public int Root(int tile, int feature) => Find(_offset[tile] + feature);

    private int RegionOf(int tile, int feature)
    {
        var root = Root(tile, feature);
        if (_region.TryGetValue(root, out var index)) return index;
        Regions.Add(new FeatureRegion());
        return _region[root] = Regions.Count - 1;
    }

    /// <summary>그 변에 닿은 도시나 길.</summary>
    private static int? EdgeFeature(PlacedTile tile, int side)
    {
        var kind = CastleRoads.Kinds[tile.Kind];
        var local = (side - tile.Rot + 4) % 4;
        var city = Array.FindIndex(kind.Cities, c => c.Contains(local));
        if (city >= 0) return city;
        var road = Array.FindIndex(kind.Roads, r => r.Contains(local));
        return road >= 0 ? kind.Cities.Length + road : null;
    }

    private static int? HalfFeature(PlacedTile tile, int half)
    {
        var kind = CastleRoads.Kinds[tile.Kind];
        var field = Array.FindIndex(kind.Fields, f => f.Contains((half - tile.Rot * 2 + 8) % 8));
        return field >= 0 ? kind.Cities.Length + kind.Roads.Length + field : null;
    }

    private int Find(int i)
    {
        while (_parent[i] != i) i = _parent[i] = _parent[_parent[i]];
        return i;
    }

    private void Union(int a, int b) => _parent[Find(a)] = Find(b);
}
