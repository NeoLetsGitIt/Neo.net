using System.Buffers;
using System.Threading.Channels;
using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>
/// 다른 서버의 이웃 존: 틱마다 프레임과 그 틱의 일을 이진 묶음 하나로 만들어 보낸다 (존 틱 스레드에서 만들고, 보내기는 서버마다 하나인 작업이).
/// 겉모습(이름 · 장비)은 바뀌었을 때와 1초마다만 싣는다.
/// </summary>
internal sealed class RemoteBorderPeer(string selfServerId, string serverId, ZoneId self, ushort neighborMapId, uint refreshTicks, Func<BorderPacketBuffer, bool> send) : IBorderPeer
{
    private readonly BorderFrame _frame = new();
    private readonly List<BorderMessage> _messages = [];
    private readonly Dictionary<uint, ushort> _sentInfo = [];
    private int _lastCount;

    /// <summary>이웃 존이 있는 서버.</summary>
    public string ServerId => serverId;

    public Zone? Local => null;

    public BorderFrame BeginFrame()
    {
        _frame.Count = 0;
        return _frame;
    }

    public void Send(in BorderMessage message) => _messages.Add(message);

    public void EndFrame(uint tick)
    {
        // 양쪽이 비어 있으면 살아 있다는 신호만 가끔
        if (_frame.Count == 0 && _lastCount == 0 && _messages.Count == 0 && tick % 8 != 0)
        {
            return;
        }

        _lastCount = _frame.Count;
        if (tick % refreshTicks == 0)
        {
            _sentInfo.Clear();
        }

        for (var i = 0; i < _frame.Count; i++)
        {
            ref var e = ref _frame.Items[i];
            if (_sentInfo.TryGetValue(e.Id, out var version) && version == e.InfoVersion)
            {
                e.Flags |= BorderEntityFlags.NoInfo;
            }
            else
            {
                _sentInfo[e.Id] = e.InfoVersion;
            }
        }

        var packet = BorderPacket.Write(selfServerId, self, neighborMapId, tick, _frame, _messages);
        _messages.Clear();
        if (!send(packet))
        {
            packet.Return();
            _sentInfo.Clear();
        }
    }
}

/// <summary>보낼 묶음 (빌린 버퍼).</summary>
internal readonly record struct BorderPacketBuffer(byte[] Buffer, int Length)
{
    public ReadOnlyMemory<byte> Memory => Buffer.AsMemory(0, Length);

    public void Return() => ArrayPool<byte>.Shared.Return(Buffer);
}

/// <summary>경계 묶음의 이진 형식 (서버끼리만 — 같은 버전의 서버라고 본다, 앞의 판 번호가 다르면 버린다).</summary>
internal static class BorderPacket
{
    private const byte Version = 1;

    public static BorderPacketBuffer Write(string serverId, ZoneId from, ushort toMap, uint tick, BorderFrame frame, List<BorderMessage> messages)
    {
        var size = 32 + serverId.Length * 3;
        for (var i = 0; i < frame.Count; i++)
        {
            size += 64 + ((frame.Items[i].Flags & BorderEntityFlags.NoInfo) != 0 ? 0 : 16 + (frame.Items[i].Info.Name?.Length ?? 0) * 3);
        }

        foreach (var m in messages)
        {
            size += 48 + ((m.From?.Length ?? 0) + (m.Text?.Length ?? 0)) * 3;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(size);
        var w = new WorldWriter(buffer);
        w.WriteU8(Version);
        w.WriteString(serverId);
        w.WriteU16(from.MapId);
        w.WriteU16(from.Channel);
        w.WriteU16(toMap);
        w.WriteU32(tick);

        w.WriteVarUInt((uint)messages.Count);
        foreach (var m in messages)
        {
            w.WriteU8((byte)m.Kind);
            w.WriteVarUInt(m.Source);
            w.WriteVarUInt(m.Target);
            w.WriteU16(m.Skill);
            w.WriteI32(m.Amount);
            w.WriteU8(m.Flags);
            w.WriteU8(m.HpPct);
            w.WriteU8(m.Hops);
            WriteFloat(ref w, m.X);
            WriteFloat(ref w, m.Z);
            w.WriteString(m.From);
            w.WriteString(m.Text);
        }

        w.WriteVarUInt((uint)frame.Count);
        for (var i = 0; i < frame.Count; i++)
        {
            ref var e = ref frame.Items[i];
            var party = e.Party?.Key ?? 0;
            var flags = e.Flags | (party != 0 ? BorderEntityFlags.HasParty : 0);
            w.WriteVarUInt(e.Id);
            w.WriteU8((byte)e.Kind);
            w.WriteU8((byte)flags);
            WriteFloat(ref w, e.X);
            WriteFloat(ref w, e.Z);
            w.WriteU8(e.Yaw);
            w.WriteU8(e.Anim);
            w.WriteVarUInt((uint)Math.Max(0, e.Hp));
            w.WriteVarUInt((uint)Math.Max(0, e.MaxHp));
            w.WriteI32(e.Defense);
            if (party != 0)
            {
                w.WriteU32((uint)party);
                w.WriteU32((uint)(party >> 32));
            }

            if ((flags & BorderEntityFlags.NoInfo) == 0)
            {
                w.WriteU16(e.InfoVersion);
                w.WriteU16(e.Info.Type);
                w.WriteU16(e.Info.Level);
                w.WriteU16(e.Info.Weapon);
                w.WriteU16(e.Info.Armor);
                w.WriteString(e.Info.Name);
            }
        }

        return new BorderPacketBuffer(buffer, w.Position);
    }

    /// <summary>묶음을 받을 존의 경계에 넣는다 (받기 스레드 — 보낸 서버마다 차례대로). 우리가 아는 이웃이 아니면 버린다.</summary>
    public static void Receive(ReadOnlySpan<byte> packet, Func<ZoneId, Zone?> find)
    {
        var r = new WorldReader(packet);
        if (r.ReadU8() != Version)
        {
            return;
        }

        var serverId = r.ReadString();
        var fromMap = r.ReadU16();
        var channel = r.ReadU16();
        var toMap = r.ReadU16();
        var tick = r.ReadU32();
        if (find(new ZoneId(toMap, channel))?.BorderOf(fromMap) is not { } border || border.Peer is not RemoteBorderPeer peer || peer.ServerId != serverId)
        {
            return;
        }

        var messages = r.ReadCount();
        for (var i = 0; i < messages; i++)
        {
            border.Inbox.Messages.Enqueue(new BorderMessage
            {
                Kind = (BorderMessageKind)r.ReadU8(),
                Source = r.ReadVarUInt(),
                Target = r.ReadVarUInt(),
                Skill = r.ReadU16(),
                Amount = r.ReadI32(),
                Flags = r.ReadU8(),
                HpPct = r.ReadU8(),
                Hops = r.ReadU8(),
                X = ReadFloat(ref r),
                Z = ReadFloat(ref r),
                From = r.ReadString(),
                Text = r.ReadString(),
            });
        }

        var frame = border.Inbox.BeginWrite();
        var count = r.ReadCount();
        for (var i = 0; i < count; i++)
        {
            ref var e = ref frame.Add();
            e.Id = r.ReadVarUInt();
            e.Kind = (EntityKind)r.ReadU8();
            e.Flags = (BorderEntityFlags)r.ReadU8();
            e.X = ReadFloat(ref r);
            e.Z = ReadFloat(ref r);
            e.Yaw = r.ReadU8();
            e.Anim = r.ReadU8();
            e.Hp = (int)r.ReadVarUInt();
            e.MaxHp = (int)r.ReadVarUInt();
            e.Defense = r.ReadI32();
            e.SessionId = 0;
            e.Party = null;
            if ((e.Flags & BorderEntityFlags.HasParty) != 0)
            {
                var low = r.ReadU32();
                var key = low | ((long)r.ReadU32() << 32);
                if (!border.Parties.TryGetValue(key, out e.Party))
                {
                    border.Parties[key] = e.Party = new PartyLink(key);
                }
            }

            if ((e.Flags & BorderEntityFlags.NoInfo) == 0)
            {
                e.InfoVersion = r.ReadU16();
                e.Info = new EntityInfo { Id = e.Id, Type = r.ReadU16(), Level = r.ReadU16(), Weapon = r.ReadU16(), Armor = r.ReadU16(), Name = r.ReadString() };
                border.Infos[e.Id] = (e.InfoVersion, e.Info);
            }
            else
            {
                (e.InfoVersion, e.Info) = border.Infos.GetValueOrDefault(e.Id); // 못 받았으면 1초 안에 다시 온다
            }
        }

        r.EnsureEnd();
        if (border.Infos.Count > 256 + 4 * count)
        {
            border.Infos.Clear();
            border.Parties.Clear();
        }

        Volatile.Write(ref border.RemoteTick, tick);
        border.Inbox.EndWrite();
    }

    private static void WriteFloat(ref WorldWriter w, float value) => w.WriteI32(BitConverter.SingleToInt32Bits(value));

    private static float ReadFloat(ref WorldReader r) => BitConverter.Int32BitsToSingle(r.ReadI32());
}

/// <summary>한 서버로 가는 경계 묶음을 차례대로 보낸다. 밀리면 (백플레인이 느림) 새 묶음을 버린다 — 상태는 다음 틱에 다시 간다.</summary>
internal sealed class BorderSender
{
    private const int Capacity = 512;
    private readonly Channel<BorderPacketBuffer> _queue = Channel.CreateBounded<BorderPacketBuffer>(new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Func<ReadOnlyMemory<byte>, Task> _publish;
    private long _failed;

    public BorderSender(Func<ReadOnlyMemory<byte>, Task> publish)
    {
        _publish = publish;
        _ = Task.Run(RunAsync);
    }

    /// <summary>보내지 못한 묶음 수.</summary>
    public long Failed => Interlocked.Read(ref _failed);

    public bool TrySend(BorderPacketBuffer packet) => _queue.Writer.TryWrite(packet);

    public void Stop() => _queue.Writer.TryComplete();

    private async Task RunAsync()
    {
        await foreach (var packet in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await _publish(packet.Memory).ConfigureAwait(false);
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _failed); // 백플레인이 끊겼다 — 이웃은 2초 뒤 경계를 닫고, 돌아오면 다시 연다
            }
            finally
            {
                packet.Return();
            }
        }
    }
}
