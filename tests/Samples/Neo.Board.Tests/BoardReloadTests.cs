using System.Text.Json;
using System.Text.Json.Nodes;
using Neo.Board.Games;

namespace Neo.Board.Tests;

/// <summary>값은 프로그램 하나에 하나라, 이 테스트가 바꾸는 동안 다른 테스트를 돌리지 않는다.</summary>
[CollectionDefinition(nameof(BoardReloadTests), DisableParallelization = true)]
[Collection(nameof(BoardReloadTests))]
public class BoardReloadTests
{
    [Fact]
    public void A_game_ends_with_the_values_it_started_with()
    {
        var folder = Directory.CreateTempSubdirectory("neo-board-settings").FullName;
        try
        {
            var game = GameCatalog.Find("world-estate")!;
            JsonElement View(GameState s) => (JsonElement)game.View(s, 0);
            GameState Start() => game.Start(["가", "나"], new GameContext(0, new Random(1)));
            var (goal, price) = (BoardRules.Current.BugChase.Goal, BoardRules.Current.WorldEstate.Tiles[1].Price);
            var old = Start();
            var edited = JsonNode.Parse(BoardRulesTests.File_, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })!;
            edited["worldEstate"]!["tiles"]![1]!["price"] = price + 10;
            edited["bugChase"]!["goal"] = goal + 1;
            File.WriteAllText(Path.Combine(folder, BoardRules.File), edited.ToJsonString());

            var prepared = BoardRules.Prepare(folder);
            Assert.True(prepared.Changed);
            Assert.Equal(price, View(Start()).GetProperty("tiles")[1].GetProperty("price").GetInt32());   // 아직 적용하지 않았다
            prepared.Apply();
            Assert.False(BoardRules.Prepare(folder).Changed);
            Assert.Equal(price + 10, View(Start()).GetProperty("tiles")[1].GetProperty("price").GetInt32());
            Assert.Equal(price, View(old).GetProperty("tiles")[1].GetProperty("price").GetInt32());
            Assert.Equal(price, View(game.Load(game.Save(old), old)).GetProperty("tiles")[1].GetProperty("price").GetInt32());
            Assert.Equal(price + 10, View(game.Load(game.Save(old))).GetProperty("tiles")[1].GetProperty("price").GetInt32());
            Assert.Contains($"먼저 {goal + 1}번 잡으면", GameGuide.All["bug-chase"][2]);
        }
        finally
        {
            BoardRules.Prepare(null).Apply();
            Directory.Delete(folder, recursive: true);
        }
    }
}
