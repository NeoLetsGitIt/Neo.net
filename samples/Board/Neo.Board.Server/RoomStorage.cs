using Microsoft.EntityFrameworkCore;

namespace Neo.Board.Server;

/// <summary>세션 저장: 켤 때 되살리고, 바뀐 세션을 1초마다 모아 저장하고, 끌 때 마지막으로 저장한다.</summary>
public sealed class RoomStorage(RoomManager rooms, IServiceScopeFactory scopes, TimeProvider clock, ILogger<RoomStorage> logger) : BackgroundService
{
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
        await FlushAsync();
    }

    private async Task FlushAsync()
    {
        if (rooms.Dirty.IsEmpty) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BoardDbContext>();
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
