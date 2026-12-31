using System.Text;
using Neo.Board.Games;

namespace Neo.Board.Tests;

/// <summary>rules.json 은 사람이 고치는 파일이다. 잘못 고치면 어디가 틀렸는지 알려야 한다.</summary>
public class BoardRulesTests
{
    internal static readonly string File_ = Read();

    [Theory]
    [InlineData("\"goalPoints\": 15", "\"goalPoints\": -1", "gemMerchant.goalPoints")]
    [InlineData("\"goalPoints\": 15", "\"goalPoint\": 15", "goalPoint")]   // 이름을 잘못 적음
    [InlineData("\"firstMeld\": 30, // 첫 등록에 필요한 합", "", "firstMeld")]   // 빠뜨림
    [InlineData("\"gems\": { \"2\": 4, \"3\": 5, \"4\": 7 }", "\"gems\": { \"2\": 4, \"3\": 5 }", "gemMerchant: gems")]
    [InlineData("\"chess\": 180", "\"chess\": 0", "turnSeconds.chess")]
    [InlineData("{ \"id\": \"fog\", \"kind\": \"fog\" },", "", "worldEstate: tiles")]
    [InlineData("\"wildfire\": 4", "\"wildfire\": 0", "wildShootout: lives")]
    public void A_wrong_value_is_named(string from, string to, string named)
    {
        Assert.Contains(from, File_);
        var e = Assert.Throws<InvalidOperationException>(() => BoardRules.Read(new MemoryStream(Encoding.UTF8.GetBytes(File_.Replace(from, to)))));
        Assert.Contains("rules.json", e.Message);
        Assert.Contains(named, e.Message);
    }

    [Fact]
    public void Turn_seconds_are_only_for_games_that_exist()
        => Assert.Empty(BoardRules.Current.TurnSeconds.Keys.Except(GameCatalog.All.Select(g => g.Info.Id)));

    [Fact]
    public void Every_city_has_a_name()
        => Assert.All(WorldEstate.Tiles, t => Assert.DoesNotContain("world_estate", t.Name));

    [Fact]
    public void Every_game_explains_its_rules_with_the_numbers_from_the_file()
    {
        Assert.Equal(GameCatalog.All.Count, GameGuide.All.Count);
        Assert.All(GameGuide.All.Values, lines => Assert.True(lines.Length >= 3));
        Assert.All(GameGuide.All.Values.SelectMany(l => l), line => Assert.DoesNotContain("{", line));
        Assert.Contains($"먼저 {BoardRules.Current.BugChase.Goal}번 잡으면", GameGuide.All["bug-chase"][2]);
        Assert.Contains("한 수에 3분", GameGuide.All["chess"][4]);
        Assert.Throws<InvalidOperationException>(() => GameGuide.Fill("{bugChase.gaol}", "rules.bug-chase.3"));
    }

    /// <summary>코드가 찾는 문구가 문구 파일에 모두 있는지 (없으면 화면에 키가 보인다).</summary>
    [Fact]
    public void Every_text_the_code_asks_for_exists()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Directory.Packages.props"))) root = root.Parent;
        var board = Path.Combine(root.FullName, "samples/Board");
        var live = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(board, "godot/localization/board-live.ko.json"))).RootElement;
        foreach (var (folder, call, exists) in new (string, string, Func<string, bool>)[]
        {
            ("Neo.Board.Games", "BoardText", key => BoardText.Get(key) != key),
            ("Neo.Board.Server", "BoardText", key => BoardText.Get(key) != key),
            ("godot", "Texts", key => live.TryGetProperty(key, out _)),
        })
        {
            var asked = Directory.EnumerateFiles(Path.Combine(board, folder), "*.cs").SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), call + @"\.Get\(\s*""([^""{]+[^.""{])""[,)]")).Select(m => m.Groups[1].Value).ToHashSet();
            Assert.NotEmpty(asked);
            Assert.All(asked, key => Assert.True(exists(key), key));
        }
    }

    private static string Read()
    {
        using var stream = typeof(BoardRules).Assembly.GetManifestResourceStream("board-rules.json")!;
        return new StreamReader(stream).ReadToEnd();
    }
}
