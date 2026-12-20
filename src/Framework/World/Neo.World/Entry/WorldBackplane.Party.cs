using System.Text.Json;
using Neo.World.Party;

namespace Neo.World.Entry;

/// <summary>파티 저장소 (메모리) — 한 프로세스 안의 여러 "서버"가 공유한다 (테스트 · 서버 1대).</summary>
public sealed partial class InMemoryWorldBackplane
{
    private static readonly JsonSerializerOptions PartyJson = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, string> _parties = new();
    private readonly Dictionary<string, string> _partyOf = new();
    private readonly Dictionary<(string To, string From), (WorldPartyInvite Invite, DateTimeOffset Expires)> _invites = new();

    public Task<WorldParty?> GetPartyAsync(string partyId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            // 부르는 쪽이 고쳐도 저장본이 바뀌지 않게 복사본을 준다 (Redis 와 같이)
            return Task.FromResult(_parties.TryGetValue(partyId, out var json) ? JsonSerializer.Deserialize<WorldParty>(json, PartyJson) : null);
        }
    }

    public Task<string?> FindPartyAsync(string userId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_partyOf.TryGetValue(userId, out var id) ? id : null);
        }
    }

    public Task<PartyWriteResult> WritePartyAsync(WorldParty party, long expectedVersion, IReadOnlyCollection<string> joined, IReadOnlyCollection<string> left, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stored = _parties.TryGetValue(party.PartyId, out var json) ? JsonSerializer.Deserialize<WorldParty>(json, PartyJson)!.Version : 0;
            if (stored != expectedVersion)
            {
                return Task.FromResult(PartyWriteResult.Conflict);
            }

            if (joined.Any(u => _partyOf.TryGetValue(u, out var other) && other != party.PartyId))
            {
                return Task.FromResult(PartyWriteResult.Taken);
            }

            _parties[party.PartyId] = JsonSerializer.Serialize(party, PartyJson);
            foreach (var user in joined)
            {
                _partyOf[user] = party.PartyId;
            }

            foreach (var user in left)
            {
                if (_partyOf.TryGetValue(user, out var current) && current == party.PartyId)
                {
                    _partyOf.Remove(user);
                }
            }

            return Task.FromResult(PartyWriteResult.Ok);
        }
    }

    public Task<bool> DeletePartyAsync(string partyId, long expectedVersion, IReadOnlyCollection<string> members, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_parties.TryGetValue(partyId, out var json) || JsonSerializer.Deserialize<WorldParty>(json, PartyJson)!.Version != expectedVersion)
            {
                return Task.FromResult(false);
            }

            _parties.Remove(partyId);
            foreach (var user in members)
            {
                if (_partyOf.TryGetValue(user, out var current) && current == partyId)
                {
                    _partyOf.Remove(user);
                }
            }

            return Task.FromResult(true);
        }
    }

    public Task StoreInviteAsync(string toUserId, WorldPartyInvite invite, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _invites[(toUserId, invite.FromCharacterId)] = (invite, Now + lifetime);
        }

        return Task.CompletedTask;
    }

    public Task<WorldPartyInvite?> TakeInviteAsync(string toUserId, string fromCharacterId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_invites.Remove((toUserId, fromCharacterId), out var entry) && entry.Expires > Now)
            {
                return Task.FromResult<WorldPartyInvite?>(entry.Invite);
            }

            return Task.FromResult<WorldPartyInvite?>(null);
        }
    }
}
