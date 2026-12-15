using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Neo.Client;

/// <summary>접속자 목록 한 쪽 (사용자 ID 순서). 다음 쪽은 <see cref="Next"/> 를 after 로 (null 이면 끝).</summary>
public sealed class OnlineUsersPage
{
    public IReadOnlyList<string> UserIds { get; set; } = Array.Empty<string>();

    public string? Next { get; set; }
}

/// <summary>접속자 수 (사람 수 — 여러 기기로 접속해도 한 명).</summary>
public sealed class OnlineCountDto
{
    public long Count { get; set; }
}

/// <summary>프레즌스 API 주소 (서버 Neo.Realtime 의 MapNeoPresenceEndpoints).</summary>
public static class PresenceRoutes
{
    public const string Prefix = "api/presence";
    public const string Online = Prefix + "/online";
    public const string OnlineCount = Prefix + "/online/count";

    /// <summary>after · take 쿼리를 붙인다.</summary>
    public static string OnlinePage(string? after, int? take)
    {
        var query = new List<string>(2);
        if (after != null) query.Add("after=" + Uri.EscapeDataString(after));
        if (take != null) query.Add("take=" + take.Value);
        return query.Count == 0 ? Online : Online + "?" + string.Join("&", query);
    }
}

/// <summary>
/// 접속자 목록 · 수 (서버 MapNeoPresenceEndpoints — 서버가 여러 대여도 같은 값). 실시간 접속 · 퇴장 알림은
/// Neo.Client.Realtime 의 NeoRealtimeConnection.PresenceChanged (서버 Neo:Realtime:PresenceEvents).
/// </summary>
public sealed class NeoPresence
{
    private readonly NeoClient _client;

    internal NeoPresence(NeoClient client) => _client = client;

    /// <summary>접속 중인 사용자 ID 한 쪽 (take 기본 100 · 서버 최대 500).</summary>
    public Task<ApiResult<OnlineUsersPage>> GetOnlineUsersAsync(string? after = null, int? take = null, CancellationToken cancellationToken = default)
        => _client.GetAsync(PresenceRoutes.OnlinePage(after, take), NeoClientJsonContext.Default.OnlineUsersPage, cancellationToken: cancellationToken);

    /// <summary>접속 중인 사람 수.</summary>
    public Task<ApiResult<OnlineCountDto>> GetOnlineCountAsync(CancellationToken cancellationToken = default)
        => _client.GetAsync(PresenceRoutes.OnlineCount, NeoClientJsonContext.Default.OnlineCountDto, cancellationToken: cancellationToken);
}
