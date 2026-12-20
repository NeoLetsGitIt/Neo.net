using System.Globalization;
using System.Text.Json;
using Neo.World.Party;
using StackExchange.Redis;

namespace Neo.World.Entry;

/// <summary>
/// 파티 저장소 (Redis). 키 (접두사 <c>{Neo:Redis:InstanceName}world:</c>):
/// <list type="bullet">
/// <item><c>party:{파티 ID}</c> 해시 v(버전) · json</item>
/// <item><c>party-of:{userId}</c> 파티 ID (사용자 → 파티 색인)</item>
/// <item><c>party-invite:{받는 userId}:{보낸 캐릭터 ID}</c> 초대 JSON (PX 수명, 꺼내기는 GETDEL)</item>
/// </list>
/// 쓰기는 Lua 한 번 — 버전 확인 · 색인 확인 · 쓰기가 원자적이다 (키 여러 개: Redis 클러스터면 같은 해시 슬롯이 아니라 쓸 수 없다 — 단일 · 복제 Redis).
/// </summary>
public sealed partial class RedisWorldBackplane
{
    private const string WritePartyScript = """
        local v = redis.call('HGET', KEYS[1], 'v') or '0'
        if v ~= ARGV[1] then return 0 end
        local joined = tonumber(ARGV[5])
        for i = 2, joined + 1 do
          local current = redis.call('GET', KEYS[i])
          if current and current ~= ARGV[4] then return -1 end
        end
        redis.call('HSET', KEYS[1], 'v', ARGV[2], 'json', ARGV[3])
        for i = 2, joined + 1 do redis.call('SET', KEYS[i], ARGV[4]) end
        for i = joined + 2, #KEYS do
          if redis.call('GET', KEYS[i]) == ARGV[4] then redis.call('DEL', KEYS[i]) end
        end
        return 1
        """;

    private const string DeletePartyScript = """
        if redis.call('HGET', KEYS[1], 'v') ~= ARGV[1] then return 0 end
        redis.call('DEL', KEYS[1])
        for i = 2, #KEYS do
          if redis.call('GET', KEYS[i]) == ARGV[2] then redis.call('DEL', KEYS[i]) end
        end
        return 1
        """;

    private RedisKey PartyKey(string partyId) => Key("party:" + partyId);

    private RedisKey PartyOfKey(string userId) => Key("party-of:" + userId);

    private RedisKey InviteKey(string toUserId, string fromCharacterId) => Key("party-invite:" + toUserId + ":" + fromCharacterId);

    public async Task<WorldParty?> GetPartyAsync(string partyId, CancellationToken cancellationToken = default)
    {
        var raw = await Db.HashGetAsync(PartyKey(partyId), "json").ConfigureAwait(false);
        return raw.HasValue ? JsonSerializer.Deserialize<WorldParty>(raw.ToString(), Json) : null;
    }

    public async Task<string?> FindPartyAsync(string userId, CancellationToken cancellationToken = default)
    {
        var raw = await Db.StringGetAsync(PartyOfKey(userId)).ConfigureAwait(false);
        return raw.HasValue ? raw.ToString() : null;
    }

    public async Task<PartyWriteResult> WritePartyAsync(WorldParty party, long expectedVersion, IReadOnlyCollection<string> joined, IReadOnlyCollection<string> left, CancellationToken cancellationToken = default)
    {
        RedisKey[] keys = [PartyKey(party.PartyId), .. joined.Select(PartyOfKey), .. left.Select(PartyOfKey)];
        var result = (long)await Db.ScriptEvaluateAsync(WritePartyScript, keys,
        [
            expectedVersion.ToString(CultureInfo.InvariantCulture),
            party.Version.ToString(CultureInfo.InvariantCulture),
            JsonSerializer.Serialize(party, Json),
            party.PartyId,
            joined.Count.ToString(CultureInfo.InvariantCulture),
        ]).ConfigureAwait(false);
        return result switch
        {
            1 => PartyWriteResult.Ok,
            -1 => PartyWriteResult.Taken,
            _ => PartyWriteResult.Conflict,
        };
    }

    public async Task<bool> DeletePartyAsync(string partyId, long expectedVersion, IReadOnlyCollection<string> members, CancellationToken cancellationToken = default)
    {
        RedisKey[] keys = [PartyKey(partyId), .. members.Select(PartyOfKey)];
        var result = await Db.ScriptEvaluateAsync(DeletePartyScript, keys, [expectedVersion.ToString(CultureInfo.InvariantCulture), partyId]).ConfigureAwait(false);
        return (long)result == 1;
    }

    public Task StoreInviteAsync(string toUserId, WorldPartyInvite invite, TimeSpan lifetime, CancellationToken cancellationToken = default)
        => Db.StringSetAsync(InviteKey(toUserId, invite.FromCharacterId), JsonSerializer.Serialize(invite, Json), lifetime);

    public async Task<WorldPartyInvite?> TakeInviteAsync(string toUserId, string fromCharacterId, CancellationToken cancellationToken = default)
    {
        var raw = await Db.StringGetDeleteAsync(InviteKey(toUserId, fromCharacterId)).ConfigureAwait(false);
        return raw.HasValue ? JsonSerializer.Deserialize<WorldPartyInvite>(raw.ToString(), Json) : null;
    }
}
