using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Ai.Contracts;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Ai;

/// <summary>AI 호출 한 번의 기록 — 한도를 세는 데 쓴다. 지시문 · 사진 · 답은 남기지 않는다.</summary>
public sealed class NeoAiUsage
{
    public Guid Id { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public DateTime AtUtc { get; set; }

    /// <summary>설정의 모델 이름 (haiku · sonnet).</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>어느 기능이 불렀나 (<see cref="AiRequest.Purpose"/>).</summary>
    public string Purpose { get; set; } = string.Empty;

    /// <summary>요금 (100만분의 1 달러). 답을 기다리는 동안은 가장 비싼 경우의 값이다.</summary>
    public long CostMicros { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    internal const int OwnerMaxLength = 128;
    internal const int NameMaxLength = 64;

    internal static void Configure(ModelBuilder builder) => builder.Entity<NeoAiUsage>(b =>
    {
        b.ToTable("NeoAiUsages");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.OwnerId).IsRequired().HasMaxLength(OwnerMaxLength);
        b.Property(x => x.Model).IsRequired().HasMaxLength(NameMaxLength);
        b.Property(x => x.Purpose).IsRequired().HasMaxLength(NameMaxLength);
        b.HasIndex(x => x.AtUtc);
        b.HasIndex(x => new { x.OwnerId, x.AtUtc });
    });
}

public sealed record AiImage(ReadOnlyMemory<byte> Data, string MediaType = "image/jpeg")
{
    /// <summary>화면이 보낸 base64 가 JPEG 인지 확인해 읽는다. 비었거나 maxChars 보다 길거나 JPEG 이 아니면 null.</summary>
    public static AiImage? FromJpegBase64(string? base64, int maxChars = 8_000_000)
    {
        if (string.IsNullOrEmpty(base64) || base64.Length > maxChars) return null;
        var bytes = new byte[base64.Length / 4 * 3 + 3];
        return Convert.TryFromBase64String(base64, bytes, out var n) && n > 3 && bytes is [0xFF, 0xD8, 0xFF, ..] ? new(bytes.AsMemory(0, n)) : null;
    }
}

/// <summary>
/// AI 에 한 번 묻는 요청. 사용자가 넣은 글 · 사진은 지시가 아니라 자료라는 것을 <see cref="Prompt"/> 나 <see cref="System"/> 에 적어 둔다.
/// </summary>
public sealed record AiRequest(string Purpose, string Prompt)
{
    public string? System { get; init; }

    /// <summary>답을 이 JSON 스키마에 맞춘다. 값이 맞는지는 받는 쪽에서 다시 확인한다.</summary>
    public string? JsonSchema { get; init; }

    public AiImage? Image { get; init; }

    /// <summary>이번 한 번만 쓸 모델 이름. 비우면 설정의 기본(저가) 모델.</summary>
    public string? Model { get; init; }
}

/// <param name="Model">실제로 쓴 모델 이름.</param>
/// <param name="CostUsd">이번 호출의 요금 (달러).</param>
public sealed record AiReply(string Text, string Model, decimal CostUsd);

public interface IAiService
{
    /// <summary>화면의 모델 선택이 쓰는 설정.</summary>
    AiSettingsDto Settings { get; }

    /// <summary>
    /// 기본(저가) 모델이나 요청에서 고른 모델에 한 번 묻는다. 한도를 넘으면 부르지 않고 실패를 돌려준다.
    /// ownerId 는 하루 횟수를 세는 단위다 (회원 · 가족 · 팀 ID).
    /// </summary>
    Task<Result<AiReply>> AskAsync(string ownerId, AiRequest request, CancellationToken cancellationToken = default);
}

internal sealed class AiService<TContext>(IServiceScopeFactory scopes, IOptionsMonitor<AiOptions> options, IAiModelClient client, TimeProvider clock, ILogger<AiService<TContext>> logger)
    : IAiService where TContext : DbContext
{
    public AiSettingsDto Settings
    {
        get
        {
            var o = options.CurrentValue;
            var models = o.Models.Where(m => m.Value.IsValid).OrderBy(m => m.Value.OutputPrice)
                .Select(m => new AiModelDto(m.Key, string.IsNullOrEmpty(m.Value.Title) ? m.Key : m.Value.Title, m.Value.ImageMaxEdge, m.Value.ImageMaxTokens)).ToList();
            var model = models.FirstOrDefault(m => string.Equals(m.Name, o.Model.Trim(), StringComparison.OrdinalIgnoreCase))?.Name ?? string.Empty;
            // 키가 없으면 서버 모델은 고를 수 없다 — 기기 안의 AI 만 남는다
            return string.IsNullOrEmpty(o.ApiKey) || model.Length == 0 ? new(string.Empty, o.OnDevice, []) : new(model, o.OnDevice, models);
        }
    }

    public async Task<Result<AiReply>> AskAsync(string ownerId, AiRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Purpose);
        if (ownerId.Length > NeoAiUsage.OwnerMaxLength) throw new ArgumentException($"ownerId 는 {NeoAiUsage.OwnerMaxLength}자까지입니다.", nameof(ownerId));
        if (request.Purpose.Length > NeoAiUsage.NameMaxLength) throw new ArgumentException($"Purpose 는 {NeoAiUsage.NameMaxLength}자까지입니다.", nameof(request));

        var o = options.CurrentValue;
        if (string.IsNullOrEmpty(o.ApiKey)) return Conflict(AiErrorCodes.Off, "neo.error.ai_off");

        var picked = !string.IsNullOrWhiteSpace(request.Model);
        var name = (picked ? request.Model! : o.Model).Trim().ToLowerInvariant();
        if (!o.Models.TryGetValue(name, out var model) || !model.IsValid)
        {
            if (picked) return Error.Failure(AiErrorCodes.UnknownModel, NeoText.Get("neo.error.ai_unknown_model"));
            logger.LogError("설정 Neo:Ai:Model '{Model}' 이 Neo:Ai:Models 에 없거나 ID · 가격이 빠졌습니다.", o.Model);
            return Conflict(AiErrorCodes.Off, "neo.error.ai_off");
        }

        var chars = request.Prompt.Length + (request.System?.Length ?? 0) + (request.JsonSchema?.Length ?? 0);
        if (chars > o.MaxPromptChars) return Error.Failure(AiErrorCodes.TooLarge, NeoText.Get("neo.error.ai_too_large"));

        var now = clock.GetUtcNow();
        var (dayStart, monthStart) = Periods(now, TimeZoneInfo.FindSystemTimeZoneById(o.TimeZone));

        // 가장 비싼 경우의 요금을 먼저 적어 두고, 답이 오면 실제 요금으로 고친다 — 동시에 여러 번 불러도 한도를 넘지 않는다.
        // 부르는 쪽의 저장하지 않은 변경이 함께 저장되지 않게 별도 스코프의 DbContext 를 쓴다
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var usage = new NeoAiUsage
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            AtUtc = now.UtcDateTime,
            Model = name,
            Purpose = request.Purpose,
            CostMicros = model.CostMicros(chars * 2L + 1_000 + (request.Image is null ? 0 : model.ImageMaxTokens), model.MaxTokens),
        };
        db.Add(usage);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var count = await db.Set<NeoAiUsage>().CountAsync(u => u.OwnerId == ownerId && u.AtUtc >= dayStart, cancellationToken).ConfigureAwait(false);
            var spent = await db.Set<NeoAiUsage>().Where(u => u.AtUtc >= monthStart).SumAsync(u => u.CostMicros, cancellationToken).ConfigureAwait(false);
            if (count > o.DailyLimit || spent > o.MonthlyLimit * 1_000_000)
            {
                await RemoveAsync(db, usage).ConfigureAwait(false);
                return count > o.DailyLimit ? Conflict(AiErrorCodes.DailyLimit, "neo.error.ai_daily_limit", o.DailyLimit) : Conflict(AiErrorCodes.MonthlyLimit, "neo.error.ai_monthly_limit");
            }
        }
        catch
        {
            await RemoveAsync(db, usage).ConfigureAwait(false);   // 아직 부르지 않았다
            throw;
        }

        try
        {
            var answer = await client.AskAsync(o, model, request, cancellationToken).ConfigureAwait(false);
            usage.InputTokens = answer.InputTokens;
            usage.OutputTokens = answer.OutputTokens;
            usage.CostMicros = model.CostMicros(answer.InputTokens, answer.OutputTokens);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);   // 화면이 끊겨도 쓴 요금은 남긴다
            return answer.Text is null ? Failed() : Result.Success(new AiReply(answer.Text, name, usage.CostMicros / 1_000_000m));
        }
        catch (AiRejectedException e)
        {
            await RemoveAsync(db, usage).ConfigureAwait(false);
            logger.LogWarning("AI 요청이 거절되었습니다: {Purpose} {Model} {Error}", request.Purpose, name, e.Message);
            return Failed();
        }
        catch (Exception e) when (e is not DbUpdateException && !cancellationToken.IsCancellationRequested)
        {
            // 답을 못 받았지만 요금이 나갔을 수 있어 적어 둔 것을 그대로 둔다
            logger.LogWarning("AI 답을 받지 못했습니다: {Purpose} {Model} {Error}", request.Purpose, name, e.GetType().Name);
            return Failed();
        }
    }

    internal static (DateTime Day, DateTime Month) Periods(DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        return (ToUtc(today), ToUtc(new DateTime(today.Year, today.Month, 1)));

        DateTime ToUtc(DateTime local) => DateTime.SpecifyKind(local - zone.GetUtcOffset(local), DateTimeKind.Utc);
    }

    private static Task<int> RemoveAsync(TContext db, NeoAiUsage usage) => db.Set<NeoAiUsage>().Where(u => u.Id == usage.Id).ExecuteDeleteAsync(CancellationToken.None);

    private static Error Failed() => Error.Failure(AiErrorCodes.Failed, NeoText.Get("neo.error.ai_failed"));

    private static Error Conflict(string code, string key, params object[] args) => Error.Conflict(code, NeoText.Get(key, args));
}
