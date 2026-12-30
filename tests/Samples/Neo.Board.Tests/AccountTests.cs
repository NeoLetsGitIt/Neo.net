using System.Text.Json;
using Microsoft.Data.Sqlite;
using Neo.Board.Games;
using Neo.Board.Server;
using Neo.Client;
using Neo.Data;

namespace Neo.Board.Tests;

/// <summary>계정에 두는 것: 혼자 하던 부엌(api/saves/cook)과 대전 전적.</summary>
[Collection(BoardHost.Collection)]
public class AccountTests
{
    private const string Save = "api/saves/cook";

    private static Task<ApiResult> PutAsync(Guest guest, object data, long version, string route = Save)
        => guest.Neo.PutAsync(route, data, RequestOptions.WithIfMatch(version));

    private static async Task<(JsonElement Dto, long Version)> ReadAsync(Guest guest)
    {
        var read = await guest.Neo.GetAsync<JsonElement>(Save);
        Assert.True(read.IsSuccess);
        Assert.Equal(read.Value.GetProperty("version").GetInt64(), read.Version);
        return (read.Value, read.Value.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task A_kitchen_is_kept_per_account_and_two_devices_cannot_overwrite_each_other()
    {
        var host = new BoardHost { KeepDatabase = true };
        var device = new Device();
        await using (host)
        {
            await using var a = await Guest.JoinAsync(host, "가람", device);
            await using var b = await Guest.JoinAsync(host, "나래");
            var (empty, version) = await ReadAsync(a);
            Assert.Equal((0, JsonValueKind.Null), (version, empty.GetProperty("data").ValueKind));

            // 버전을 모르고는 쓸 수 없고, 처음 쓰기는 한 번만 된다
            Assert.Equal(428, (await a.Neo.PutAsync(Save, new { coins = 1 })).Error!.Status);
            Assert.True((await PutAsync(a, new { coins = 1 }, 0)).IsSuccess);
            Assert.True((await PutAsync(a, new { coins = 2 }, 0)).Error!.IsVersionMismatch);

            // 다른 기기가 먼저 저장했으면 옛 버전으로 덮어쓰지 못한다
            Assert.True((await PutAsync(a, new { coins = 3 }, 1)).IsSuccess);
            Assert.True((await PutAsync(a, new { coins = 4 }, 1)).Error!.IsVersionMismatch);
            Assert.Equal(3, (await ReadAsync(a)).Dto.GetProperty("data").GetProperty("coins").GetInt32());

            // 남의 것은 보이지 않고, 정하지 않은 이름과 너무 큰 것은 받지 않는다
            Assert.Equal(0, (await ReadAsync(b)).Version);
            Assert.Equal(404, (await PutAsync(a, new { }, 0, "api/saves/other")).Error!.Status);
            Assert.Equal(400, (await PutAsync(b, new { text = new string('x', 65 * 1024) }, 0)).Error!.Status);
            using var stranger = new NeoClient(new NeoClientOptions { BaseUrl = host.Server.BaseAddress, HttpMessageHandler = host.Server.CreateHandler() });
            Assert.Equal(401, (await stranger.GetAsync<JsonElement>(Save)).Error!.Status);
        }

        await using var again = new BoardHost(host.Database);
        await using var back = await Guest.JoinAsync(again, "가람", device);
        Assert.Equal(2, (await ReadAsync(back)).Version);
    }

    [Fact]
    public async Task A_database_from_before_these_tables_gets_them_and_keeps_its_accounts()
    {
        var host = new BoardHost { KeepDatabase = true };
        var device = new Device();
        await using (host)
            await using (await Guest.JoinAsync(host, "가람", device)) { }

        await using (var db = new SqliteConnection(SqliteFile.ConnectionString(host.Database, "")))
        {
            await db.OpenAsync();
            var drop = db.CreateCommand();
            drop.CommandText = "DROP TABLE UserSaves; DROP TABLE BoardRecords;";
            await drop.ExecuteNonQueryAsync();
        }

        await using var again = new BoardHost(host.Database);
        await using var back = await Guest.JoinAsync(again, "가람", device);   // 같은 기기의 같은 계정이라야 이 별명을 다시 쓴다
        Assert.True((await PutAsync(back, new { coins = 1 }, 0)).IsSuccess);
    }

    [Fact]
    public async Task Duels_add_to_both_records()
    {
        await using var host = new BoardHost();
        await using var a = await Guest.JoinAsync(host, "가람");
        await using var b = await Guest.JoinAsync(host, "나래");
        var game = new CookDuel().Info.Id;
        var route = BoardRoutes.Records.Replace("{game}", game, StringComparison.Ordinal);
        Assert.Equal(new RecordDto(0, 0, 0), (await a.Neo.GetAsync<RecordDto>(route)).Value);

        for (var round = 1; round <= 2; round++)
        {
            var id = (await a.CreateAsync(game, RoomMode.Public, 2)).Value.GetProperty("id").GetString()!;
            Assert.True((await b.EnterAsync(id)).IsSuccess);
            Assert.True((await b.PostAsync(id, "leave")).IsSuccess);   // 겨루다 나가면 진다
            Assert.True((await a.PostAsync(id, "leave")).IsSuccess);

            for (var i = 0; i < 100 && (await b.Neo.GetAsync<RecordDto>(route)).Value.Losses < round; i++) await Task.Delay(50);
            Assert.Equal(new RecordDto(round, 0, 0), (await a.Neo.GetAsync<RecordDto>(route)).Value);
            Assert.Equal(new RecordDto(0, round, 0), (await b.Neo.GetAsync<RecordDto>(route)).Value);
        }
    }
}
