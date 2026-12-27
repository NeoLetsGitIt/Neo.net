using System.Diagnostics;
using System.Text.Json;
using Neo.Client;
using Neo.Client.Realtime;

namespace Neo.SpeedCheck;

/// <summary>
/// 보드게임: 세션마다 네 명이 앉아 컬러 원카드를 둔다. 차례인 사람이 잠깐 생각한 뒤 내거나 뽑는다.
/// 재는 것은 사람이 느끼는 시간 — 한 사람이 누른 때부터 같은 세션의 다른 사람 화면에 닿을 때까지.
/// </summary>
internal static class BoardCheck
{
    private const int Seats = 4;
    private const int HandGoal = 7; // 이보다 많으면 내고, 아니면 뽑는다 — 판이 끝나지 않고 손패가 비슷하게 유지된다

    public static async Task<List<Result>> RunAsync(ServerProcess server, int rooms, TimeSpan think, TimeSpan duration)
    {
        var tables = Enumerable.Range(0, rooms).Select(_ => new Table(think)).ToList();
        var joining = new Meter();
        var started = Stopwatch.GetTimestamp();
        try
        {
            await Parallel.ForEachAsync(tables.SelectMany((t, r) => Enumerable.Range(0, Seats).Select(s => (Table: t, Name: $"속도{r}x{s}"))), new ParallelOptions { MaxDegreeOfParallelism = 16 },
                async (one, _) =>
                {
                    var at = Stopwatch.GetTimestamp();
                    await one.Table.SeatAsync(server.Url, one.Name);
                    joining.Add(at);
                });
            var joined = joining.Finish($"가입 + 접속 ({rooms * Seats}명)", Stopwatch.GetElapsedTime(started));

            await Task.WhenAll(tables.Select(t => t.StartAsync()));
            await Task.Delay(TimeSpan.FromSeconds(2)); // 처음 컴파일되는 시간은 빼고
            var acts = new Meter();
            foreach (var table in tables) table.Meter = acts;
            await Task.Delay(duration);
            foreach (var table in tables) table.Meter = null;
            return [joined, acts.Finish($"누르면 남의 화면까지 (세션 {rooms}개)", duration)];
        }
        finally
        {
            foreach (var table in tables) await table.DisposeAsync();
        }
    }

    private sealed class Table(TimeSpan think) : IAsyncDisposable
    {
        private readonly List<(NeoClient Client, NeoRealtimeConnection Hub)> _players = [];
        private string _id = "";
        private long _actedAt;
        private int _actor = -1;

        public volatile Meter? Meter;

        public async Task SeatAsync(Uri url, string name)
        {
            var client = new NeoClient(new NeoClientOptions { BaseUrl = url, DeviceCredentialStore = new Device() });
            Need((await client.Auth.LoginAsGuestAsync()).IsSuccess, "게스트 로그인");
            Need((await client.PutAsync<object, JsonElement>("api/board/me", new { handle = name })).IsSuccess, "아이디 정하기");
            var hub = new NeoRealtimeConnection(client, "hubs/board");
            hub.On<JsonElement>("board.room", room => OnRoom(hub, room));
            Need((await hub.StartAsync()).IsSuccess, "실시간 연결");
            lock (_players) _players.Add((client, hub));
        }

        public async Task StartAsync()
        {
            var made = await _players[0].Client.PostAsync<object, JsonElement>("api/board/rooms", new { game = "color-cards", mode = "public", capacity = Seats });
            Need(made.IsSuccess, "세션 만들기");
            _id = made.Value.GetProperty("id").GetString()!;
            foreach (var (client, _) in _players.Skip(1)) Need((await client.PostAsync<object, JsonElement>($"api/board/rooms/{_id}/join", new { })).IsSuccess, "참여");
            Need((await _players[0].Client.PostAsync($"api/board/rooms/{_id}/start", new { })).IsSuccess, "시작");
        }

        private void OnRoom(NeoRealtimeConnection hub, JsonElement room)
        {
            if (room.GetProperty("play") is not { ValueKind: JsonValueKind.Object } play) return;
            var you = room.GetProperty("you").GetInt32();
            var actor = Volatile.Read(ref _actor);
            if (actor >= 0 && actor != you) Meter?.Add(Volatile.Read(ref _actedAt));
            if (play.GetProperty("waiting").EnumerateArray().Any(seat => seat.GetInt32() == you)) _ = ActAsync(hub, you, play.GetProperty("view"));
        }

        private async Task ActAsync(NeoRealtimeConnection hub, int you, JsonElement view)
        {
            var hand = view.GetProperty("hand").GetArrayLength();
            var card = view.GetProperty("playable").EnumerateArray().Select(c => c.GetString()!).FirstOrDefault(c => c[0] != 'w');
            var drawn = view.TryGetProperty("drawn", out var d) && d.ValueKind == JsonValueKind.String;
            object action = card is not null && hand > HandGoal ? new { type = "play", card } : new { type = drawn ? "pass" : "draw" };
            await Task.Delay(think);
            Volatile.Write(ref _actedAt, Stopwatch.GetTimestamp());
            Volatile.Write(ref _actor, you);
            try
            {
                var result = await hub.InvokeAsync<JsonElement>("Act", _id, action);
                if (result.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String) Meter?.Error();
            }
            catch (Exception) when (Meter is null) { } // 재기가 끝나 연결을 닫는 중
            catch (Exception) { Meter?.Error(); }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var (client, hub) in _players)
            {
                await hub.DisposeAsync();
                client.Dispose();
            }
        }

        private static void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException($"보드게임: {what} 실패");
        }
    }

    private sealed class Device : IDeviceCredentialStore
    {
        private DeviceCredential? _credential;

        public Task<DeviceCredential?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_credential);

        public Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken = default)
        {
            _credential = credential;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            _credential = null;
            return Task.CompletedTask;
        }
    }
}
