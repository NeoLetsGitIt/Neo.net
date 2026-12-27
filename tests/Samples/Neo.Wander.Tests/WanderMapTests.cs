using Microsoft.Extensions.Configuration;
using NeoWander;

namespace Neo.Wander.Tests;

/// <summary>3D 클라이언트(samples/World/godot3d)가 함께 갖는 맵 표와 길찾기 — 서버 설정이 바뀌면 여기서 알려 준다.</summary>
public class WanderMapTests
{
    private static IConfigurationSection[] ServerZones() => World().GetSection("Zones").GetChildren().ToArray();

    private static IConfigurationSection World()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "samples/World/Neo.Wander.Server/world.content.json"))) root = root.Parent!;
        return new ConfigurationBuilder().AddJsonFile(Path.Combine(root.FullName, "samples/World/Neo.Wander.Server/world.content.json")).Build()
            .GetSection("Neo:World");
    }

    private static MapRect Rect(IConfigurationSection s) => new(s.GetValue<float>("X"), s.GetValue<float>("Z"), s.GetValue<float>("Width"), s.GetValue<float>("Height"));

    [Fact]
    public void Client_maps_match_the_server_settings()
    {
        var zones = ServerZones();
        Assert.Equal(zones.Length, WanderMaps.All.Length);
        foreach (var zone in zones)
        {
            var map = WanderMaps.All.Single(m => m.Id == zone.GetValue<int>("MapId"));
            Assert.Equal((zone.GetValue<float>("Width"), zone.GetValue<float>("Height")), (map.Width, map.Height));
            Assert.Equal(zone.GetSection("Obstacles").GetChildren().Select(Rect), map.Obstacles);
            Assert.Equal(zone.GetSection("Exits").GetChildren().Select(e => (Rect(e), e.GetValue<int>("TargetMapId"))), map.Exits.Select(e => (e.Area, e.TargetMapId)));
        }
    }

    [Fact]
    public void Client_continent_matches_the_server_settings()
    {
        var places = World().GetSection("Continents").GetChildren()
            .SelectMany(c => c.GetSection("Zones").GetChildren().Select(z => (Map: z.GetValue<int>("MapId"), Continent: c.GetValue<int>("Id"), X: z.GetValue<float>("X"), Z: z.GetValue<float>("Z"))))
            .ToDictionary(p => p.Map);
        foreach (var map in WanderMaps.All)
        {
            Assert.Equal(places.TryGetValue(map.Id, out var p) ? (p.Continent, p.X, p.Z) : (0, 0, 0), (map.Continent, map.OriginX, map.OriginZ));
        }
    }

    [Fact]
    public void Paths_go_across_the_border_of_a_continent()
    {
        var land = WanderMaps.LandOf(WanderMaps.Grove);
        Assert.Equal((384f, 192f), (land.Width, land.Height));
        Assert.Same(land, WanderMaps.LandOf(WanderMaps.Meadow));
        Assert.Same(WanderMaps.Cave, WanderMaps.LandOf(WanderMaps.Cave));
        Assert.Equal([(300f, 96f)], new WanderPath(land).Find(96, 96, 300, 96)); // 곧게
        Assert.True(new WanderPath(land).IsBlocked(192 + 44, 44));               // 숲의 장애물은 대륙 좌표로
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Paths_walk_around_what_the_server_blocks(int mapId)
    {
        var map = WanderMaps.All.Single(m => m.Id == mapId);
        var path = new WanderPath(map);
        var random = new Random(mapId);
        for (var i = 0; i < 400; i++)
        {
            var (x, z) = Free();
            var (tx, tz) = Free();
            var route = path.Find(x, z, tx, tz);
            Assert.NotEmpty(route);
            Assert.Equal((tx, tz), route[^1]);
            foreach (var (nx, nz) in route)
            {
                // 20Hz 로 6 m/s — 한 걸음 0.3m
                var steps = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt((nx - x) * (nx - x) + (nz - z) * (nz - z)) / 0.3f));
                for (var s = 1; s <= steps; s++) Assert.DoesNotContain(map.Obstacles, o => o.Contains(x + (nx - x) * s / steps, z + (nz - z) * s / steps));
                (x, z) = (nx, nz);
            }
        }

        (float X, float Z) Free()
        {
            while (true)
            {
                var (x, z) = (1 + random.NextSingle() * (map.Width - 2), 1 + random.NextSingle() * (map.Height - 2));
                if (!path.IsBlocked(x, z)) return (x, z);
            }
        }
    }

    [Fact]
    public void Clicking_inside_an_obstacle_goes_to_its_edge()
    {
        var route = new WanderPath(WanderMaps.Meadow).Find(50, 126, 63, 126);
        var (x, z) = route[^1];
        Assert.False(WanderMaps.Meadow.Obstacles[0].Contains(x, z));
        Assert.True(MathF.Abs(x - 60) < 2);
    }
}
