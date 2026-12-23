using Microsoft.Extensions.DependencyInjection;
using Neo.Infrastructure;
using Neo.Infrastructure.Redis;
using Neo.World.Tests;

namespace Neo.Integration.Tests;

/// <summary>
/// 월드 입장 (M3) 을 실제 Redis 로: 게이트웨이 + 존 서버 두 대(각자 Redis 연결)가 디렉터리 · 티켓(GETDEL) · 세션 잠금(Lua) · pub/sub 을 공유한다.
/// 시나리오는 Neo.Framework.Tests 의 WorldEntryScenarios (메모리 백플레인과 같은 것).
/// </summary>
public sealed class RedisWorldEntryTests : WorldEntryScenarios
{
    private readonly string _instance = Env.Unique("it:") + ":";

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

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Ticket_single_use_expiry_and_server() => Ticket_is_single_use_expires_and_is_bound_to_its_server();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Duplicate_login_across_servers() => Duplicate_login_on_another_server_kicks_the_first_session();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Sanction_kick() => Sanction_kicks_world_sessions_on_every_server();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Directory_lease_expiry() => Directory_drops_servers_whose_lease_expired_and_frees_their_channels();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Channel_overflow() => Full_channel_opens_a_new_channel_on_the_least_loaded_server();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Cross_server_transfer() => Exit_moves_to_another_server_with_a_transfer_ticket();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Same_server_transfer() => Exit_to_a_map_on_the_same_server_moves_in_memory();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Cross_server_whisper() => Whisper_reaches_a_character_on_another_server();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Reconnect_grace() => Reconnect_within_grace_reattaches_and_after_grace_the_character_leaves();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Border_across_servers() => Border_between_servers_is_visible_and_crossed_on_a_standby_connection();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Border_fallback() => Border_without_a_standby_falls_back_to_transfer_at_the_same_place();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Border_cancel_and_dead_neighbor() => Walking_away_cancels_the_standby_and_a_dead_neighbor_becomes_a_wall_until_replaced();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Party_across_servers() => Party_forms_across_servers_and_routes_chat_vitals_and_leader_changes();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Party_transfer_reconnect_logout() => Party_survives_transfer_and_reconnect_but_not_logout();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Party_instance() => Party_instance_is_opened_by_the_leader_shared_by_members_and_closed_when_empty();
}
