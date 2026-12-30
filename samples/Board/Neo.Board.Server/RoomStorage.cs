using Microsoft.EntityFrameworkCore;

namespace Neo.Board.Server;

/// <summary>세션 저장: 켤 때 되살리고, 바뀐 세션을 1초마다 모아 저장하고, 끌 때 마지막으로 저장한다.</summary>
public sealed class RoomStorage(RoomManager rooms, RoomNotifier notify, IServiceScopeFactory scopes, TimeProvider clock, ILogger<RoomStorage> logger) : BackgroundService
{
    private readonly SemaphoreSlim _stopping = new(1, 1);
    private bool _stopped;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BoardDbContext>();
        foreach (var record in await db.Rooms.AsNoTracking().ToListAsync(cancellationToken))
        {
            try
            {
                if (Room.Load(record.Json) is { } room) rooms.Restore(room);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "세션을 되살리지 못했습니다: {Room}", record.Id);
                await db.Rooms.Where(r => r.Id == record.Id).ExecuteDeleteAsync(cancellationToken);
            }
        }

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) await FlushAsync();
        }
        catch (OperationCanceledException) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        // 끄기는 두 곳에서 동시에 불릴 수 있다 (테스트 호스트와 app.Run). 먼저 온 쪽이 다 저장할 때까지 나머지를 세워,
        // 저장하는 도중에 서비스가 치워지지 않게 한다
        await _stopping.WaitAsync(cancellationToken);
        try
        {
            if (!_stopped) await FlushAsync();
            _stopped = true;
        }
        finally
        {
            _stopping.Release();
        }
    }

    private async Task AddRecordsAsync(BoardDbContext db)
    {
        while (rooms.Finished.TryPeek(out var game))
        {
            try
            {
                for (var seat = 0; seat < game.Players.Length; seat++)
                {
                    var record = await db.Records.FindAsync(game.Players[seat], game.Game);
                    if (record is null) db.Records.Add(record = new GameRecord { UserId = game.Players[seat], Game = game.Game });
                    if (!game.Winners.Contains(seat)) record.Losses++;
                    else if (game.Winners.Length > 1) record.Draws++;
                    else record.Wins++;
                }

                await db.SaveChangesAsync();
                rooms.Finished.TryDequeue(out _);
                notify.Lobby();   // 화면이 전적을 다시 읽는다
            }
            catch (Exception e)
            {
                logger.LogError(e, "전적 저장 실패 — 다음에 다시: {Game}", game.Game);
                db.ChangeTracker.Clear();
                return;
            }
        }
    }

    private async Task FlushAsync()
    {
        if (rooms.Dirty.IsEmpty && rooms.Finished.IsEmpty) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BoardDbContext>();
        await AddRecordsAsync(db);
        foreach (var id in rooms.Dirty.Keys.ToList())
        {
            if (!rooms.Dirty.TryRemove(id, out var room)) continue;
            try
            {
                string? json;
                lock (room.Gate) json = room.Closed ? null : room.Save();
                var now = clock.GetUtcNow().UtcDateTime;
                if (json is null) await db.Rooms.Where(r => r.Id == id).ExecuteDeleteAsync();
                else if (await db.Rooms.Where(r => r.Id == id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Json, json).SetProperty(r => r.UpdatedAtUtc, now)) == 0)
                {
                    db.Rooms.Add(new RoomRecord { Id = id, Json = json, UpdatedAtUtc = now });
                    await db.SaveChangesAsync();
                }
            }
            catch (Exception e)
            {
                logger.LogError(e, "세션 저장 실패 — 다음에 다시: {Room}", id);
                rooms.Dirty.TryAdd(id, room);
                db.ChangeTracker.Clear();
            }
        }
    }
}
