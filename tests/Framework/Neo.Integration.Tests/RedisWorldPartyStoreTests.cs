using Microsoft.Extensions.DependencyInjection;
using Neo.Infrastructure;
using Neo.Infrastructure.Redis;
using Neo.World.Entry;
using Neo.World.Party;
using Neo.World.Tests;

namespace Neo.Integration.Tests;

/// <summary>파티 저장소 (M7) 를 실제 Redis 로 — Lua 한 번에 버전 · 색인 확인. 시나리오는 Neo.Framework.Tests 의 WorldPartyStoreScenarios.</summary>
public sealed class RedisWorldPartyStoreTests : WorldPartyStoreScenarios, IDisposable
{
    private ServiceProvider? _provider;

    protected override IWorldPartyStore Store()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNeoInfrastructure();
        services.AddNeoRedis(o =>
        {
            o.ConnectionString = Env.Get("NEO_IT_REDIS");
            o.InstanceName = Env.Unique("it:") + ":";
        });
        services.AddSingleton<RedisWorldBackplane>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<RedisWorldBackplane>();
    }

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Versioned_writes() => Writes_are_versioned_and_members_cannot_join_two_parties();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Invites() => Invites_are_taken_once_and_expire();

    [IntegrationFact("NEO_IT_REDIS")]
    public Task Instance_claims() => Instance_claims_are_compare_and_set_and_expire();

    public void Dispose() => _provider?.Dispose();
}
