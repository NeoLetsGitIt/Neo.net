using Microsoft.Extensions.DependencyInjection;
using Neo.Framework.Tests;
using Neo.Infrastructure;
using Neo.Infrastructure.Redis;
using Neo.World.Entry;
using StackExchange.Redis;

namespace Neo.Integration.Tests;

/// <summary>
/// 월드 저장 · 원장 · 길드 · 계정 창고 · 거래를 실제 Redis 백플레인으로: 게이트웨이와 존 서버 두 대가 각자 Redis 에 붙어
/// 세션 잠금 · 디렉터리 임대 · 존 이동 티켓 · 서버 사이 메시지(길드 채팅 · 접속 상태 · 금고 알림 · 창고 잠금)를 나눈다.
/// 시나리오는 Neo.Framework.Tests 의 <see cref="WorldPersistenceTests"/> (메모리 백플레인 + SQLite 파일 DB 와 같은 것) —
/// 백플레인이 걸린 것만 고른다 (한 서버 안에서 끝나는 저장 · 퀘스트는 메모리로 충분하다).
/// </summary>
public sealed class RedisWorldPersistenceTests : IAsyncDisposable
{
    private readonly RedisWorldPersistenceRun _run = new();

    public ValueTask DisposeAsync() => _run.DisposeAsync();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Transfer_saves_before_handover() => _run.Transfer_to_another_server_saves_before_the_handover();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Duplicate_login_kick_saves() => _run.Duplicate_login_kick_saves_before_the_new_server_loads();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Crash_and_lease_expiry() => _run.Crash_loses_at_most_the_last_interval_and_never_duplicates_gold();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Graceful_shutdown_and_grace_expiry() => _run.Graceful_shutdown_and_grace_expiry_save();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Character_endpoints_respect_the_session_lock() => _run.Character_endpoints();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Party_loot_sharing() => _run.Party_members_nearby_share_exp_and_round_robin_splits_gold_and_takes_turns_for_items();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Guild_across_servers() => _run.Guild_lifecycle_across_two_zone_servers_with_ranks_chat_presence_and_bank();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Guild_concurrency() => _run.Guild_concurrent_accepts_respect_capacity_concurrent_withdrawals_never_overdraw_and_a_lost_ledger_reply_deposits_once();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Storage_shared_by_an_account() => _run.Account_storage_is_shared_by_the_characters_of_one_account_and_refuses_character_bound_items();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Storage_never_duplicates() => _run.Account_storage_never_duplicates_on_a_lost_ledger_reply_concurrent_requests_or_a_login_moving_to_another_server();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Mail_across_servers() => _run.Mail_reaches_online_players_on_other_servers_and_offline_characters_and_validates_every_attachment();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Mail_returns_and_lost_replies() => _run.Mail_survives_a_lost_ledger_reply_limits_sends_and_returns_unclaimed_mail_to_the_sender();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Auction_house_shared_by_servers() => _run.Auction_house_is_shared_by_two_servers_and_pays_everyone_by_mail();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Auction_races() => _run.Auction_bids_race_across_servers_and_lost_replies_never_create_or_destroy_assets();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Trade_settles_once() => _run.Trade_swaps_gold_and_items_in_one_ledger_operation_and_double_confirm_settles_once();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Trade_closes() => _run.Trade_closes_on_decline_timeout_cancel_moving_away_zone_transfer_and_disconnect();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Trade_fails_whole() => _run.Trade_settlement_fails_whole_when_an_offer_was_spent_elsewhere_or_the_bag_is_full();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Trade_lost_ledger_reply() => _run.Trade_settles_once_when_the_ledger_reply_is_lost_and_finishes_when_a_side_drops_mid_settlement();
}

/// <summary>
/// <see cref="WorldPersistenceTests"/> 를 Redis 백플레인으로 (테스트 클래스가 아니다 — internal 이라 xUnit 이 그대로 찾지 않는다).
/// 테스트가 들여다보는 세션 잠금 · 디렉터리는 같은 접두사로 따로 붙은 <see cref="RedisWorldBackplane"/> 하나로 읽는다.
/// </summary>
internal sealed class RedisWorldPersistenceRun : WorldPersistenceTests
{
    private readonly string _instance = Env.Unique("it:") + ":";
    private ConnectionMultiplexer? _redis;
    private RedisWorldBackplane? _probe;

    protected override void UseBackplane(IServiceCollection services)
    {
        services.AddNeoInfrastructure();
        services.AddNeoRedis(o =>
        {
            o.ConnectionString = Env.Get("NEO_IT_REDIS");
            o.InstanceName = _instance;
        });
        services.UseRedisWorldBackplane();
    }

    private RedisWorldBackplane Probe
    {
        get
        {
            if (_probe is null)
            {
                var options = new RedisOptions { ConnectionString = Env.Get("NEO_IT_REDIS"), InstanceName = _instance };
                _redis = ConnectionMultiplexer.Connect(options.ConnectionString);
                _probe = new RedisWorldBackplane(_redis, options);
            }
            return _probe;
        }
    }

    protected override IWorldSessionStore Sessions => Probe;

    protected override IWorldDirectory Directory => Probe;

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_redis is not null) await _redis.DisposeAsync();
    }
}
