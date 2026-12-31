using Neo.Board.Games;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Neo.Core.Results;
using Neo.Data.EntityFramework;
using Neo.Identity;

namespace Neo.Board.Server;

/// <summary>사용자가 정한 아이디 — 게임 안 이름이자 초대할 때 쓰는 주소. 대소문자만 다른 것은 같은 아이디로 본다.</summary>
public sealed class BoardProfile
{
    public string UserId { get; set; } = "";
    public string Handle { get; set; } = "";
    public string HandleKey { get; set; } = "";
}

/// <summary>자기 화면이 따로 있는 게임에서 겨룬 결과의 합 — 서버가 판정한 판만 센다.</summary>
public sealed class GameRecord
{
    public string UserId { get; set; } = "";
    public string Game { get; set; } = "";
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Draws { get; set; }
}

/// <summary>세션 하나의 저장본 (JSON) — 서버를 다시 켜도 하던 판을 잇는다.</summary>
public sealed class RoomRecord
{
    public string Id { get; set; } = "";
    public string Json { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class BoardDbContext(DbContextOptions<BoardDbContext> options) : NeoIdentityDbContext<NeoUser>(options)
{
    public DbSet<BoardProfile> Profiles => Set<BoardProfile>();
    public DbSet<RoomRecord> Rooms => Set<RoomRecord>();

    public DbSet<GameRecord> Records => Set<GameRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<BoardProfile>(p =>
        {
            p.ToTable("BoardProfiles");
            p.HasKey(x => x.UserId);
            p.Property(x => x.Handle).HasMaxLength(20);
            p.Property(x => x.HandleKey).HasMaxLength(20);
            p.HasIndex(x => x.HandleKey).IsUnique();
        });
        builder.Entity<RoomRecord>(r =>
        {
            r.ToTable("BoardRooms");
            r.Property(x => x.Id).HasMaxLength(16);
        });
        builder.Entity<GameRecord>(r =>
        {
            r.ToTable("BoardRecords");
            r.HasKey(x => new { x.UserId, x.Game });
            r.Property(x => x.Game).HasMaxLength(40);
        });
        builder.AddNeoUserSaves<NeoUser>();
    }
}

public sealed partial class ProfileService(BoardDbContext db)
{
    [GeneratedRegex(@"^[0-9A-Za-z가-힣_]{2,12}$")]
    private static partial Regex HandlePattern();

    private static string Key(string handle) => handle.Trim().ToUpperInvariant();

    public Task<string?> HandleAsync(string userId, CancellationToken ct)
        => db.Profiles.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.Handle).FirstOrDefaultAsync(ct);

    public Task<BoardProfile?> FindAsync(string handle, CancellationToken ct)
        => db.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.HandleKey == Key(handle), ct);

    public async Task<RecordDto> RecordAsync(string userId, string game, CancellationToken ct)
        => await db.Records.AsNoTracking().Where(r => r.UserId == userId && r.Game == game).Select(r => new RecordDto(r.Wins, r.Losses, r.Draws)).FirstOrDefaultAsync(ct)
            ?? new RecordDto(0, 0, 0);

    public async Task<Result<string>> SetHandleAsync(string userId, string? handle, CancellationToken ct)
    {
        handle = handle?.Trim() ?? "";
        if (!HandlePattern().IsMatch(handle)) return Error.Validation(BoardText.Get("room_server.id_rule"));
        var profile = await db.Profiles.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (profile is null) db.Profiles.Add(profile = new BoardProfile { UserId = userId });
        profile.Handle = handle;
        profile.HandleKey = Key(handle);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (EfStore.IsDuplicateKey(e)) { return Error.Conflict("board.handle_taken", BoardText.Get("room_server.id_taken")); }
        return Result.Success(handle);
    }
}
