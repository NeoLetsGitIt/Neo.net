using System.Text;
using Neo.Board.Games;

namespace Neo.Board.Tests;

/// <summary>rules.json 은 사람이 고치는 파일이다. 잘못 고치면 어디가 틀렸는지 알려야 한다.</summary>
public class BoardRulesTests
{
    private static readonly string File_ = Read();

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

    private static string Read()
    {
        using var stream = typeof(BoardRules).Assembly.GetManifestResourceStream("board-rules.json")!;
        return new StreamReader(stream).ReadToEnd();
    }
}
