using Neo.World.Auction;
using Neo.World.Characters;
using Neo.World.Guild;
using Neo.World.Mail;
using Neo.World.Party;
using Neo.World.Quest;
using Neo.World.Storage;
using Neo.World.Trade;

namespace Neo.World.Entry;

/// <summary>
/// 기능마다의 이벤트 · 메서드를 한 곳에서 (게임 코드 · 지표가 이 호스트 하나만 알면 되게). 하는 일은 각 기능에 있다 —
/// 새 코드는 기능을 바로 받아 써도 된다 (<see cref="WorldMailFeature"/> · <see cref="WorldTradeFeature"/> …).
/// </summary>
public sealed partial class WorldEntryHost
{
    /// <inheritdoc cref="WorldRewards.GoldPicked"/>
    public event Action<string, int>? GoldPicked { add => Feature<WorldRewards>().GoldPicked += value; remove => Feature<WorldRewards>().GoldPicked -= value; }

    /// <inheritdoc cref="WorldRewards.MonsterKilled"/>
    public event Action<string, int>? MonsterKilled { add => Feature<WorldRewards>().MonsterKilled += value; remove => Feature<WorldRewards>().MonsterKilled -= value; }

    /// <inheritdoc cref="WorldTradeFeature.Closed"/>
    public event Action<WorldTradeOutcome>? TradeClosed { add => Feature<WorldTradeFeature>().Closed += value; remove => Feature<WorldTradeFeature>().Closed -= value; }

    /// <inheritdoc cref="WorldQuestFeature.Completed"/>
    public event Action<string, ushort>? QuestCompleted { add => Feature<WorldQuestFeature>().Completed += value; remove => Feature<WorldQuestFeature>().Completed -= value; }

    /// <inheritdoc cref="WorldStorageFeature.Changed"/>
    public event Action<string, byte, double>? StorageChanged { add => Feature<WorldStorageFeature>().Changed += value; remove => Feature<WorldStorageFeature>().Changed -= value; }

    /// <inheritdoc cref="WorldGuildFeature.Changed"/>
    public event Action<string, byte>? GuildChanged { add => Feature<WorldGuildFeature>().Changed += value; remove => Feature<WorldGuildFeature>().Changed -= value; }

    /// <inheritdoc cref="WorldGuildFeature.BankChanged"/>
    public event Action<string, long, double>? GuildBankChanged { add => Feature<WorldGuildFeature>().BankChanged += value; remove => Feature<WorldGuildFeature>().BankChanged -= value; }

    /// <inheritdoc cref="WorldMailFeature.Handled"/>
    public event Action<string, byte, byte, double>? MailHandled { add => Feature<WorldMailFeature>().Handled += value; remove => Feature<WorldMailFeature>().Handled -= value; }

    /// <inheritdoc cref="WorldAuctionFeature.Handled"/>
    public event Action<string, byte, byte, double>? AuctionHandled { add => Feature<WorldAuctionFeature>().Handled += value; remove => Feature<WorldAuctionFeature>().Handled -= value; }

    /// <inheritdoc cref="WorldAuctionFeature.Settled"/>
    public event Action<long>? AuctionSettled { add => Feature<WorldAuctionFeature>().Settled += value; remove => Feature<WorldAuctionFeature>().Settled -= value; }

    /// <inheritdoc cref="WorldTradeFeature.ActiveTrades"/>
    public int ActiveTrades => Feature<WorldTradeFeature>().ActiveTrades;

    /// <inheritdoc cref="WorldPartyFeature.PartyOf"/>
    public WorldParty? PartyOf(string userId) => _party.PartyOf(userId);

    /// <inheritdoc cref="WorldGuildFeature.GuildOf"/>
    public WorldGuild? GuildOf(string userId) => Feature<WorldGuildFeature>().GuildOf(userId);

    /// <inheritdoc cref="WorldPartyFeature.SendPartyChat"/>
    public bool SendPartyChat(long sessionId, string speaker, string text) => _party.SendPartyChat(sessionId, speaker, text);

    /// <inheritdoc cref="WorldGuildFeature.SendGuildChat"/>
    public bool SendGuildChat(long sessionId, string speaker, string text) => Feature<WorldGuildFeature>().SendGuildChat(sessionId, speaker, text);

    /// <inheritdoc cref="WorldMailFeature.SendSystemMailAsync"/>
    public Task<byte> SendSystemMailAsync(string characterId, string characterName, string subject, string body, WorldAssets assets, Guid mailId, CancellationToken cancellationToken = default)
        => Feature<WorldMailFeature>().SendSystemMailAsync(characterId, characterName, subject, body, assets, mailId, cancellationToken);
}
