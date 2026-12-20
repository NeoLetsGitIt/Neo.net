using System.Globalization;
using StackExchange.Redis;

namespace Neo.World.Entry;

/// <summary>
/// 인스턴스 기록 (Redis): <c>instance:{주인}:{맵}</c> = <c>{번호}|{서버 ID}</c> (PX 임대). 바꾸기 · 늘리기 · 지우기는 번호를 확인하는 Lua 한 번.
/// </summary>
public sealed partial class RedisWorldBackplane : IWorldInstanceStore
{
    private const string ClaimInstanceScript = """
        local current = redis.call('GET', KEYS[1])
        local number = '0'
        if current then number = string.match(current, '^(%d+)|') end
        if (not current and ARGV[3] == '0') or (current and number == ARGV[3]) then
          redis.call('SET', KEYS[1], ARGV[1], 'PX', ARGV[2])
          return ARGV[1]
        end
        return current
        """;

    private const string RenewInstanceScript = """
        local current = redis.call('GET', KEYS[1])
        if current and string.sub(current, 1, #ARGV[1] + 1) == ARGV[1] .. '|' then
          redis.call('PEXPIRE', KEYS[1], ARGV[2])
          return 1
        end
        return 0
        """;

    private const string ReleaseInstanceScript = """
        local current = redis.call('GET', KEYS[1])
        if current and string.sub(current, 1, #ARGV[1] + 1) == ARGV[1] .. '|' then
          redis.call('DEL', KEYS[1])
        end
        return 0
        """;

    private RedisKey InstanceKey(string owner, ushort mapId) => Key("instance:" + owner + ":" + mapId.ToString(CultureInfo.InvariantCulture));

    public async Task<WorldInstanceClaim?> GetInstanceAsync(string owner, ushort mapId, CancellationToken cancellationToken = default)
        => Parse(mapId, await Db.StringGetAsync(InstanceKey(owner, mapId)).ConfigureAwait(false));

    public async Task<WorldInstanceClaim?> ClaimInstanceAsync(string owner, WorldInstanceClaim claim, uint replacing, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        var result = await Db.ScriptEvaluateAsync(ClaimInstanceScript, [InstanceKey(owner, claim.MapId)],
        [
            claim.Instance.ToString(CultureInfo.InvariantCulture) + "|" + claim.ServerId,
            Milliseconds(lease),
            replacing.ToString(CultureInfo.InvariantCulture),
        ]).ConfigureAwait(false);
        return result.IsNull ? null : Parse(claim.MapId, (RedisValue)result);
    }

    public async Task<bool> RenewInstanceAsync(string owner, ushort mapId, uint instance, TimeSpan lease, CancellationToken cancellationToken = default)
        => (long)await Db.ScriptEvaluateAsync(RenewInstanceScript, [InstanceKey(owner, mapId)],
            [instance.ToString(CultureInfo.InvariantCulture), Milliseconds(lease)]).ConfigureAwait(false) == 1;

    public Task ReleaseInstanceAsync(string owner, ushort mapId, uint instance, CancellationToken cancellationToken = default)
        => Db.ScriptEvaluateAsync(ReleaseInstanceScript, [InstanceKey(owner, mapId)], [instance.ToString(CultureInfo.InvariantCulture)]);

    private static string Milliseconds(TimeSpan lease) => ((long)Math.Max(1, lease.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture);

    private static WorldInstanceClaim? Parse(ushort mapId, RedisValue raw)
    {
        if (!raw.HasValue)
        {
            return null;
        }

        var text = raw.ToString();
        var bar = text.IndexOf('|', StringComparison.Ordinal);
        return bar > 0 && uint.TryParse(text.AsSpan(0, bar), NumberStyles.None, CultureInfo.InvariantCulture, out var instance)
            ? new WorldInstanceClaim(mapId, instance, text[(bar + 1)..])
            : null;
    }
}
