using Neo.World.Entry;
using Neo.World.Party;
using Neo.World.Tests;

namespace Neo.Framework.Tests;

public sealed class WorldPartyStoreTests : WorldPartyStoreScenarios
{
    private readonly InMemoryWorldBackplane _backplane = new();

    protected override IWorldPartyStore Store() => _backplane;

    [Fact]
    public Task Versioned_writes() => Writes_are_versioned_and_members_cannot_join_two_parties();

    [Fact]
    public Task Invites() => Invites_are_taken_once_and_expire();

    [Fact]
    public Task Instance_claims() => Instance_claims_are_compare_and_set_and_expire();
}
