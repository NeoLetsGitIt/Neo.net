using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Results;
using Neo.Data.EntityFramework;
using Neo.Web.Errors;

namespace Neo.Identity;

/// <summary>회원 한 명이 한 앱에서 하던 것 (JSON 하나). 내용은 앱만 알고, 서버는 크기와 버전만 본다.</summary>
public sealed class UserSave
{
    public string UserId { get; set; } = string.Empty;
    public string Slot { get; set; } = string.Empty;
    public string Data { get; set; } = string.Empty;

    /// <summary>저장할 때마다 1씩 는다. 저장한 적이 없으면 0으로 본다.</summary>
    public long Version { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>저장한 것이 없으면 Data 는 null, Version 은 0.</summary>
public sealed record UserSaveDto(JsonElement? Data, long Version, DateTime? UpdatedAtUtc);

public sealed class UserSaveOptions
{
    /// <summary>쓸 수 있는 이름과 그 최대 크기(바이트). 없는 이름은 404.</summary>
    public Dictionary<string, int> Slots { get; } = new(StringComparer.Ordinal);

    /// <summary>저장에 붙일 레이트 리밋 정책 이름.</summary>
    public string? RateLimitPolicy { get; set; }
}

/// <summary>
/// 하던 것을 계정에 두고 기기를 옮겨 이어 한다. 회원이 있는 DbContext 에 테이블 하나를 더하고 주소 둘을 연다.
/// 두 기기가 겹쳐 저장하면 나중 것이 412 를 받는다 — 어느 것을 남길지는 화면이 묻는다 (@neo/game-client 의 createCloudSave).
/// 서버가 내용을 판정하지 않으므로 다른 사람과 견주는 값(순위 · 결제한 재화)은 여기 두지 않는다.
/// </summary>
public static class UserSaveExtensions
{
    public const string Route = "api/saves/{slot}";

    public static ModelBuilder AddNeoUserSaves<TUser>(this ModelBuilder builder) where TUser : NeoUser
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Entity<UserSave>(e =>
        {
            e.ToTable("UserSaves");
            e.HasKey(s => new { s.UserId, s.Slot });
            e.Property(s => s.Slot).HasMaxLength(50);
            e.HasOne<TUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>GET(읽기) · PUT(저장, <c>If-Match: "읽은 버전"</c> 필수) <c>api/saves/{slot}</c>. 로그인해야 한다.</summary>
    public static IEndpointRouteBuilder MapNeoUserSaves<TContext>(this IEndpointRouteBuilder endpoints, Action<UserSaveOptions> configure) where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new UserSaveOptions();
        configure(options);
        var api = endpoints.MapGroup(string.Empty).WithTags("Saves").RequireAuthorization();

        api.MapGet(Route, async (string slot, ClaimsPrincipal user, [FromServices] TContext db, HttpContext http, CancellationToken ct) =>
        {
            if (!options.Slots.ContainsKey(slot)) return NoSlot(http);
            var userId = Id(user);
            var save = await db.Set<UserSave>().AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId && s.Slot == slot, ct).ConfigureAwait(false);
            NeoResults.SetETag(http, save?.Version ?? 0);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(save is null
                ? new UserSaveDto(null, 0, null)
                : new UserSaveDto(JsonSerializer.Deserialize<JsonElement>(save.Data), save.Version, DateTime.SpecifyKind(save.UpdatedAtUtc, DateTimeKind.Utc)));
        }).WithName("GetSave").Produces<UserSaveDto>();

        var put = api.MapPut(Route, async (string slot, JsonElement data, [FromHeader(Name = "If-Match")] string? ifMatch,
            ClaimsPrincipal user, [FromServices] TContext db, [FromServices] TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            if (!options.Slots.TryGetValue(slot, out var limit)) return NoSlot(http);
            if (!NeoResults.HasIfMatchVersion(ifMatch)) return NeoResults.PreconditionRequired(http);
            if (!NeoResults.TryParseIfMatch(ifMatch, out var parsed) || parsed is not { } version) return NeoResults.InvalidIfMatch(http);
            var json = data.GetRawText();
            if (data.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(json) > limit)
                return NeoResults.Problem(Error.Validation($"저장할 것은 {limit}바이트 안의 JSON 객체여야 합니다."), http);

            var next = version + 1;
            if (!await WriteAsync(db, new UserSave { UserId = Id(user), Slot = slot, Data = json, Version = next, UpdatedAtUtc = clock.GetUtcNow().UtcDateTime }, ct).ConfigureAwait(false))
                return NeoResults.Problem(Error.VersionMismatch(), http);
            NeoResults.SetETag(http, next);
            return Results.NoContent();
        }).WithName("PutSave").Produces(StatusCodes.Status204NoContent).WithMetadata(new RequestSizeLimitAttribute(options.Slots.Values.Append(0).Max() + 1024));
        if (options.RateLimitPolicy is { } policy) put.RequireRateLimiting(policy);

        return endpoints;
    }

    /// <summary>바로 앞 버전 위에만 쓴다. 그사이 바뀌었으면 false.</summary>
    private static async Task<bool> WriteAsync(DbContext db, UserSave save, CancellationToken ct)
    {
        if (save.Version > 1)
        {
            return await db.Set<UserSave>()
                .Where(s => s.UserId == save.UserId && s.Slot == save.Slot && s.Version == save.Version - 1)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Data, save.Data).SetProperty(s => s.Version, save.Version).SetProperty(s => s.UpdatedAtUtc, save.UpdatedAtUtc), ct)
                .ConfigureAwait(false) == 1;
        }

        db.Add(save);
        try { await db.SaveChangesAsync(ct).ConfigureAwait(false); }
        catch (DbUpdateException e) when (EfStore.IsDuplicateKey(e)) { return false; }
        return true;
    }

    private static string Id(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub")!;

    private static IResult NoSlot(HttpContext http) => NeoResults.Problem(Error.NotFound("save.no_slot", "그런 저장 이름이 없습니다."), http);
}
