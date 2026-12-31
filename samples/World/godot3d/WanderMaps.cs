using System;
using System.Collections.Generic;

namespace NeoWander;

/// <summary>맵 위의 네모 (m) — 서버 <c>ZoneRect</c> 와 같다.</summary>
public readonly record struct MapRect(float X, float Z, float Width, float Height)
{
    public float CenterX => X + Width / 2;

    public float CenterZ => Z + Height / 2;

    public bool Contains(float x, float z) => x >= X && z >= Z && x < X + Width && z < Z + Height;
}

/// <summary>맵 출구와 화면에 쓰는 이름.</summary>
public sealed record MapExit(MapRect Area, int TargetMapId, string Label);

public enum MapTheme
{
    Meadow,
    Grove,
    Cave,
}

/// <summary>클라이언트가 그리고 길을 찾는 데 쓰는 맵 정보.</summary>
public sealed record WanderMap(int Id, string Name, float Width, float Height, MapTheme Theme, MapRect[] Obstacles, MapExit[] Exits)
{
    /// <summary>심리스 대륙 (서버 <c>Neo:World:Continents</c>). 0 이면 혼자 있는 맵.</summary>
    public int Continent { get; init; }

    /// <summary>대륙 안에서 이 맵의 왼쪽 위 (m).</summary>
    public float OriginX { get; init; }

    public float OriginZ { get; init; }
}

/// <summary>
/// 맵 표 — 서버는 장애물 · 출구의 위치를 보내지 않아(크기만 <c>ZoneInfo</c> 로) 클라이언트가 함께 갖는다.
/// 맵의 네모는 맵 좌표, 화면 · 길찾기는 <see cref="LandOf"/> 의 대륙 좌표로 한다.
/// 서버 <c>appsettings.json</c> 의 <c>Neo:World:Zones</c> · <c>Continents</c> 와 같아야 한다 — <c>Neo.Wander.Tests</c> 가 확인한다. 판정은 언제나 서버가 한다.
/// </summary>
public static class WanderMaps
{
    public static readonly WanderMap Meadow = new(1, Texts.Get("map.1"), 192, 192, MapTheme.Meadow,
        [new(60, 120, 12, 12)],
        []) { Continent = 1 };

    public static readonly WanderMap Grove = new(2, Texts.Get("map.2"), 192, 192, MapTheme.Grove,
        [new(40, 40, 8, 8), new(120, 50, 10, 6), new(70, 140, 6, 14), new(150, 130, 12, 8)],
        [new(new(6, 58, 10, 4), 3, Texts.Get("map.dungeon"))]) { Continent = 1, OriginX = 192 };

    public static readonly WanderMap Cave = new(3, Texts.Get("map.3"), 96, 96, MapTheme.Cave,
        [new(30, 55, 12, 4), new(56, 55, 12, 4)],
        [new(new(40, 92, 16, 4), 2, Texts.Get("map.2"))]);

    public static readonly WanderMap[] All = [Meadow, Grove, Cave];

    private static readonly Dictionary<int, WanderMap> s_lands = new();

    /// <summary>걸어서 이어진 맵들 (대륙이 아니면 자기만).</summary>
    public static WanderMap[] PartsOf(WanderMap map) => map.Continent == 0 ? [map] : Array.FindAll(All, m => m.Continent == map.Continent);

    /// <summary>이 맵이 든 땅 전체를 맵 하나로 (대륙 좌표의 장애물 · 출구). 대륙이 아니면 그 맵 그대로. 같은 대륙이면 같은 인스턴스.</summary>
    public static WanderMap LandOf(WanderMap map)
    {
        if (map.Continent == 0) return map;
        if (s_lands.TryGetValue(map.Continent, out var land)) return land;
        var parts = PartsOf(map);
        var (width, height) = (0f, 0f);
        var obstacles = new List<MapRect>();
        var exits = new List<MapExit>();
        foreach (var p in parts)
        {
            MapRect Move(MapRect r) => r with { X = r.X + p.OriginX, Z = r.Z + p.OriginZ };
            (width, height) = (MathF.Max(width, p.OriginX + p.Width), MathF.Max(height, p.OriginZ + p.Height));
            foreach (var o in p.Obstacles) obstacles.Add(Move(o));
            foreach (var e in p.Exits) exits.Add(e with { Area = Move(e.Area) });
        }

        return s_lands[map.Continent] = new WanderMap(-map.Continent, Texts.Get("map.continent"), width, height, map.Theme, [.. obstacles], [.. exits]) { Continent = map.Continent };
    }

    /// <summary>모르는 맵이면 크기만 맞춘 빈 들판.</summary>
    public static WanderMap Of(int id, float width, float height)
    {
        foreach (var map in All)
        {
            if (map.Id == id) return map;
        }

        return new WanderMap(id, Texts.Get("map.unknown", id), width, height, MapTheme.Meadow, [], []);
    }
}

/// <summary>
/// 클릭 이동의 길찾기: 서버와 같은 1m 막힌 칸 격자 위의 A* (8방향, 모서리를 질러가지 않는다) → 곧게 보이는 데까지 이어 꺾임을 줄인다.
/// 서버는 여전히 걸음마다 속도 · 충돌을 검증한다 — 여기서는 벽에 막혀 되돌려지지 않을 길을 고를 뿐이다.
/// </summary>
public sealed class WanderPath
{
    /// <summary>벽에서 떨어져 걷는 거리 (m) — 모서리에 걸리지 않게.</summary>
    private const float Margin = 0.35f;

    private static readonly (int X, int Z)[] s_steps = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)];

    private readonly bool[] _blocked;
    private readonly int _cols;
    private readonly int _rows;

    public WanderPath(WanderMap map)
    {
        _cols = (int)MathF.Ceiling(map.Width);
        _rows = (int)MathF.Ceiling(map.Height);
        _blocked = new bool[_cols * _rows];
        foreach (var r in map.Obstacles)
        {
            for (var z = Math.Max(0, (int)MathF.Floor(r.Z)); z < Math.Min(_rows, MathF.Ceiling(r.Z + r.Height)); z++)
            {
                for (var x = Math.Max(0, (int)MathF.Floor(r.X)); x < Math.Min(_cols, MathF.Ceiling(r.X + r.Width)); x++)
                {
                    _blocked[z * _cols + x] = true;
                }
            }
        }
    }

    public bool IsBlocked(float x, float z) => x < 0 || z < 0 || x >= _cols || z >= _rows || _blocked[(int)z * _cols + (int)x];

    /// <summary>곧게 걸어갈 수 있는가 (벽에서 <see cref="Margin"/> 만큼 떨어져).</summary>
    public bool IsClear(float x0, float z0, float x1, float z1)
    {
        var (dx, dz) = (x1 - x0, z1 - z0);
        var length = MathF.Sqrt(dx * dx + dz * dz);
        if (length < 0.001f) return true;
        var (sx, sz) = (-dz / length * Margin, dx / length * Margin);
        var steps = Math.Max(1, (int)MathF.Ceiling(length / 0.25f));
        for (var i = 1; i <= steps; i++)
        {
            var (x, z) = (x0 + dx * i / steps, z0 + dz * i / steps);
            if (IsBlocked(x, z) || IsWall(x + sx, z + sz) || IsWall(x - sx, z - sz)) return false;
        }

        return true;
    }

    // 맵 밖은 벽으로 치지 않는다 (가장자리를 따라 걸을 수 있게)
    private bool IsWall(float x, float z) => x >= 0 && z >= 0 && x < _cols && z < _rows && _blocked[(int)z * _cols + (int)x];

    /// <summary>
    /// (x0, z0) 에서 (x1, z1) 까지 들를 곳 (끝 포함). 목적지가 막혀 있으면 가장 가까운 빈칸까지, 갈 수 없으면 빈 목록.
    /// </summary>
    public List<(float X, float Z)> Find(float x0, float z0, float x1, float z1)
    {
        var result = new List<(float X, float Z)>();
        x1 = Math.Clamp(x1, 0.1f, _cols - 0.1f);
        z1 = Math.Clamp(z1, 0.1f, _rows - 0.1f);
        if (IsBlocked(x1, z1) && !NearestFree(ref x1, ref z1)) return result;
        if (IsClear(x0, z0, x1, z1))
        {
            result.Add((x1, z1));
            return result;
        }

        var start = Cell(x0, z0);
        var goal = Cell(x1, z1);
        var from = new Dictionary<int, int> { [start] = start };
        var cost = new Dictionary<int, float> { [start] = 0 };
        var open = new PriorityQueue<int, float>();
        open.Enqueue(start, 0);
        while (open.TryDequeue(out var cell, out _) && cell != goal)
        {
            var (cx, cz) = (cell % _cols, cell / _cols);
            foreach (var (dx, dz) in s_steps)
            {
                var (nx, nz) = (cx + dx, cz + dz);
                if (nx < 0 || nz < 0 || nx >= _cols || nz >= _rows || _blocked[nz * _cols + nx]) continue;
                if (dx != 0 && dz != 0 && (_blocked[cz * _cols + nx] || _blocked[nz * _cols + cx])) continue;
                var next = nz * _cols + nx;
                var total = cost[cell] + (dx != 0 && dz != 0 ? 1.4142f : 1f);
                if (cost.TryGetValue(next, out var known) && known <= total) continue;
                cost[next] = total;
                from[next] = cell;
                var (hx, hz) = (nx - goal % _cols, nz - goal / _cols);
                open.Enqueue(next, total + MathF.Sqrt(hx * hx + hz * hz));
            }
        }

        if (!from.ContainsKey(goal)) return result;
        var cells = new List<(float X, float Z)> { (x1, z1) };
        for (var cell = goal; cell != start; cell = from[cell])
        {
            cells.Add((cell % _cols + 0.5f, cell / _cols + 0.5f));
        }

        cells.Reverse();
        // 지금 자리에서 곧게 보이는 가장 먼 곳까지 건너뛴다
        var (px, pz) = (x0, z0);
        for (var i = 0; i < cells.Count;)
        {
            var far = i;
            for (var j = cells.Count - 1; j > i; j--)
            {
                if (IsClear(px, pz, cells[j].X, cells[j].Z))
                {
                    far = j;
                    break;
                }
            }

            result.Add(cells[far]);
            (px, pz) = cells[far];
            i = far + 1;
        }

        return result;
    }

    private int Cell(float x, float z) => Math.Clamp((int)z, 0, _rows - 1) * _cols + Math.Clamp((int)x, 0, _cols - 1);

    private bool NearestFree(ref float x, ref float z)
    {
        var best = float.MaxValue;
        var (bx, bz) = (x, z);
        for (var cz = Math.Max(0, (int)z - 16); cz < Math.Min(_rows, (int)z + 17); cz++)
        {
            for (var cx = Math.Max(0, (int)x - 16); cx < Math.Min(_cols, (int)x + 17); cx++)
            {
                if (_blocked[cz * _cols + cx]) continue;
                var (dx, dz) = (cx + 0.5f - x, cz + 0.5f - z);
                if (dx * dx + dz * dz >= best) continue;
                best = dx * dx + dz * dz;
                (bx, bz) = (cx + 0.5f, cz + 0.5f);
            }
        }

        (x, z) = (bx, bz);
        return best < float.MaxValue;
    }
}
