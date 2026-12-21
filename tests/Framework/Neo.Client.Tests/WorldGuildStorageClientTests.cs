using System.Reflection;
using Neo.Client.World;
using Neo.World.Protocol;
using ServerChat = Neo.World.Chat;
using ServerGuild = Neo.World.Guild;
using ServerStorage = Neo.World.Storage;

namespace Neo.Client.Tests;

/// <summary>
/// 월드 SDK 의 길드 · 계정 창고 상태 (<see cref="WorldGuild"/> · <see cref="WorldStorage"/>) — 서버 메시지를 차례로 넣어 본다.
/// 실제 서버와 붙인 흐름은 Neo Wander 샘플 테스트.
/// </summary>
public sealed class WorldGuildStorageClientTests
{
    [Fact]
    public void Guild_follows_state_presence_bank_and_invites()
    {
        var guild = new WorldGuild();
        var events = new List<string>();
        guild.Changed += () => events.Add($"changed:{guild.Members.Count}");
        guild.PresenceChanged += (id, online) => events.Add($"presence:{id}:{online}");
        guild.BankChanged += b => events.Add($"bank:{b.Gold}:{b.Delta}");
        guild.Invited += i => events.Add($"invited:{i.GuildId}");
        guild.Result += r => events.Add($"result:{r.Action}:{r.Code}");
        Assert.False(guild.InGuild);

        // 초대 두 번(같은 길드는 하나) → 들어가면 초대가 비워진다
        guild.Handle(new GuildInvited { GuildId = "g-1", GuildName = "사자", FromName = "Pia" });
        guild.Handle(new GuildInvited { GuildId = "g-1", GuildName = "사자", FromName = "Pia" });
        guild.Handle(new GuildInvited { GuildId = "g-2", GuildName = "곰", FromName = "Cy" });
        Assert.Equal(2, guild.Invites.Count);
        var state = new GuildState { GuildId = "g-1", Name = "사자", Bank = 30 };
        state.Members.Add(new GuildMemberInfo { Id = "c-1", Name = "Pia", Rank = WorldGuildRanks.Master, Online = true });
        state.Members.Add(new GuildMemberInfo { Id = "c-2", Name = "Bo", Rank = WorldGuildRanks.Member, Online = false });
        guild.Handle(state);
        Assert.True(guild.InGuild);
        Assert.Empty(guild.Invites);
        Assert.Equal(("사자", 30u), (guild.Name, guild.Bank));
        Assert.Equal(WorldGuildRanks.Master, guild.RankOf("c-1"));
        Assert.Equal(0, guild.RankOf("nobody"));

        // 접속 상태 · 금고
        guild.Handle(new GuildPresence { Id = "c-2", Online = true });
        Assert.True(guild.TryGetMember("c-2", out var bo) && bo.Online);
        guild.Handle(new GuildBank { Gold = 20, By = "Bo", Delta = -10 });
        Assert.Equal(20u, guild.Bank);
        guild.Handle(new GuildResult { Action = WorldGuildActions.Kick, Code = WorldGuildResultCodes.Ok, Name = "사자" });

        // 빈 GuildState = 길드가 없다 (떠남 · 강퇴 · 해산)
        guild.Handle(new GuildState());
        Assert.False(guild.InGuild);
        Assert.Empty(guild.Members);
        Assert.Equal(
            ["invited:g-1", "invited:g-1", "invited:g-2", "changed:2", "presence:c-2:True", "bank:20:-10", "result:5:0", "changed:0"],
            events);

        guild.Handle(new GuildInvited { GuildId = "g-3", GuildName = "늑대", FromName = "Dee" });
        guild.Forget("g-3");
        Assert.Empty(guild.Invites);
    }

    [Fact]
    public void Storage_opens_follows_contents_and_closes_on_reset_or_distance()
    {
        var storage = new WorldStorage();
        var (catalogs, changes) = (0, 0);
        storage.CatalogChanged += () => catalogs++;
        storage.Changed += () => changes++;
        var catalog = new StorageCatalog { Slots = 50 };
        catalog.Npcs.Add(new QuestNpcInfo { Id = 50, Name = "창고지기", MapId = 1, X = 64, Z = 66 });
        storage.Handle(catalog);
        Assert.Equal((1, 50, false), (storage.Npcs.Count, storage.Slots, storage.IsOpen));

        var contents = new StorageContents { NpcId = 50, Gold = 40, Slots = 50 };
        contents.Items.Add(new ItemStack { ItemId = 7, Count = 3 });
        storage.Handle(contents);
        Assert.Equal(((ushort)50, 40u, 3u, 0u), (storage.OpenNpcId, storage.Gold, storage.CountOf(7), storage.CountOf(8)));

        // 넣기 거절(멀어짐)이면 서버가 닫았다 — 열기 거절은 열린 창고를 건드리지 않는다
        storage.Handle(new StorageResult { Action = WorldStorageActions.Open, Code = WorldStorageResultCodes.TooFar });
        Assert.True(storage.IsOpen);
        storage.Handle(new StorageResult { Action = WorldStorageActions.Deposit, Code = WorldStorageResultCodes.TooFar });
        Assert.False(storage.IsOpen);
        Assert.Empty(storage.Items);

        storage.Handle(contents);
        storage.Reset(); // 다시 입장 · 존 이동
        Assert.False(storage.IsOpen);
        Assert.Equal(1, storage.Npcs.Count); // NPC 목록은 남는다
        Assert.Equal((1, 2), (catalogs, changes));
    }

    [Fact]
    public void Codes_match_the_server()
    {
        AssertSameConstants(typeof(ServerGuild.GuildRanks), typeof(WorldGuildRanks));
        AssertSameConstants(typeof(ServerGuild.GuildActions), typeof(WorldGuildActions));
        AssertSameConstants(typeof(ServerGuild.GuildResultCodes), typeof(WorldGuildResultCodes));
        AssertSameConstants(typeof(ServerStorage.StorageActions), typeof(WorldStorageActions));
        AssertSameConstants(typeof(ServerStorage.StorageResultCodes), typeof(WorldStorageResultCodes));
        Assert.Equal(ServerChat.ChatChannels.Guild, WorldChatChannels.Guild);
        Assert.Equal(ServerChat.ChatResultCodes.NoGuild, WorldChatResultCodes.NoGuild);
        Assert.Equal(Neo.World.Characters.WorldCharacterErrors.InGuild, WorldErrorCodes.CharacterInGuild);
    }

    /// <summary>서버 상수 표와 SDK 상수 표가 이름 · 값까지 같다 (서버에 코드가 늘면 SDK 도).</summary>
    private static void AssertSameConstants(Type server, Type client)
    {
        static Dictionary<string, object?> Read(Type type) => type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .ToDictionary(f => f.Name, f => f.GetRawConstantValue());
        Assert.Equal(Read(server), Read(client));
    }
}
