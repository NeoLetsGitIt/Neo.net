using System.Diagnostics;
using System.Net;
using Neo.World;
using Neo.World.Protocol;
using Neo.World.Udp;
using Neo.World.Zones;
using FakeSession = Neo.Framework.Tests.WorldZoneTests.FakeSession;

namespace Neo.Framework.Tests;

/// <summary>
/// UDP 이동 채널의 서버 쪽 (docs/MMORPG_SERVER_DESIGN.md §4.3): 데이터그램 서명 · 순번 창, 채널의 받기 검사, 존이 무엇을 UDP 로 보내고 잃은 것을 어떻게 다시 보내는지.
/// 소켓 없이 — 존이 내보낸 데이터그램을 잡아 두고 클라이언트의 확인을 손으로 만든다. 실제 소켓 · SDK 는 Neo.Client.Tests 의 WorldUdpClientTests.
/// </summary>
public sealed class WorldUdpTests
{
    private static readonly byte[] s_key = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];

    // ── 데이터그램 ──

    [Fact]
    public void Window_accepts_each_sequence_once_even_out_of_order()
    {
        var w = new WorldDatagramWindow();
        Assert.False(w.TryAccept(0));
        Assert.True(w.TryAccept(5));
        Assert.False(w.TryAccept(5));
        Assert.True(w.TryAccept(3));
        Assert.False(w.TryAccept(3));
        Assert.True(w.TryAccept(6));
        Assert.True(w.Contains(3));
        Assert.False(w.Contains(4));
        Assert.True(w.Contains(5));
        Assert.True(w.TryAccept(37)); // 5 가 창의 끝(32)에 걸린다
        Assert.True(w.Contains(5));
        Assert.False(w.Contains(4));
        Assert.True(w.TryAccept(38));
        Assert.False(w.Contains(5)); // 창 밖
        Assert.False(w.TryAccept(5)); // 너무 오래됐다 — 다시 받지 않는다
        Assert.True(w.Contains(6));
        Assert.True(w.TryAccept(1000));
        Assert.Equal(0u, w.Bits);
    }

    [Fact]
    public void Window_agrees_with_a_plain_set_for_random_orders()
    {
        var random = new Random(3);
        var w = new WorldDatagramWindow();
        var seen = new HashSet<uint>();
        uint head = 1;
        for (var i = 0; i < 20_000; i++)
        {
            head += (uint)random.Next(0, 3);
            var seq = (uint)Math.Max(1, head + random.Next(-45, 3));
            var latest = seen.Count == 0 ? 0 : seen.Max();
            var expected = !seen.Contains(seq) && (seq > latest || latest - seq <= 32);
            Assert.Equal(expected, w.TryAccept(seq));
            if (expected)
            {
                seen.Add(seq);
                seen.RemoveWhere(s => s + 100 < seq);
            }
        }
    }

    [Fact]
    public void Signature_covers_every_byte_and_the_direction()
    {
        using var signer = new WorldDatagramSigner(s_key);
        var datagram = new byte[WorldDatagram.Overhead + 5];
        WorldDatagram.WriteHeader(datagram, new WorldDatagramHeader { Direction = WorldDatagram.ToServer, ChannelId = 7, Sequence = 9, Ack = 3, AckBits = 5, ReliableTick = 11 });
        signer.Sign(datagram);
        Assert.True(signer.Verify(datagram));
        for (var i = 0; i < datagram.Length; i++)
        {
            datagram[i] ^= 1;
            Assert.False(signer.Verify(datagram), $"{i}번째 바이트");
            datagram[i] ^= 1;
        }

        Assert.True(WorldDatagram.TryReadHeader(datagram, WorldDatagram.ToServer, out var header));
        Assert.Equal((7u, 9u, 3u, 5u, 11u), (header.ChannelId, header.Sequence, header.Ack, header.AckBits, header.ReliableTick));
        Assert.False(WorldDatagram.TryReadHeader(datagram, WorldDatagram.ToClient, out _));
        Assert.False(WorldDatagram.TryReadHeader(datagram.AsSpan(0, WorldDatagram.Overhead - 1), WorldDatagram.ToServer, out _));
    }

    // ── 채널 ──

    [Fact]
    public void Channel_rejects_forged_replayed_and_lying_datagrams()
    {
        var output = new Capture();
        var channel = new UdpChannel(1, s_key, new FakeSession(), new WorldOptions(), output, Stopwatch.GetTimestamp());
        var home = Address(1000);
        var thief = Address(2000);

        // 다른 키로 서명 — 주소도 바뀌지 않는다
        var forged = Datagram(1, seq: 1, key: new byte[32]);
        Assert.Equal(UdpReceiveResult.BadSignature, Receive(channel, forged, thief));
        Assert.Null(channel.Remote);

        var first = Datagram(1, seq: 1);
        Assert.Equal(UdpReceiveResult.Ok, Receive(channel, first, home));
        Assert.Equal(home, channel.Remote);

        // 그대로 다시 보내기 (다른 곳에서) — 버리고, 보내는 곳도 그대로
        Assert.Equal(UdpReceiveResult.Duplicate, Receive(channel, first, thief));
        Assert.Equal(home, channel.Remote);

        // NAT 가 바뀌면 더 새 순번으로만 따라간다. 늦게 온 옛 데이터그램은 주소를 되돌리지 않는다
        Assert.Equal(UdpReceiveResult.Ok, Receive(channel, Datagram(1, seq: 3), thief));
        Assert.Equal(thief, channel.Remote);
        Assert.Equal(UdpReceiveResult.Ok, Receive(channel, Datagram(1, seq: 2), home));
        Assert.Equal(thief, channel.Remote);

        // 보내지 않은 순번을 받았다고 한다 — 믿지 않는다
        channel.Commit();
        Assert.Equal(UdpReceiveResult.Ok, Receive(channel, Datagram(1, seq: 4, ack: 50), home));
        Assert.Equal(0u, channel.Poll().Acked.Latest);
        Assert.Equal(UdpReceiveResult.Ok, Receive(channel, Datagram(1, seq: 5, ack: 1), home));
        Assert.Equal(1u, channel.Poll().Acked.Latest);

        channel.Close();
        Assert.Equal(UdpReceiveResult.UnknownChannel, Receive(channel, Datagram(1, seq: 6), home));
    }

    [Fact]
    public void Channel_rate_limit_drops_and_then_disconnects()
    {
        var options = new WorldOptions { RateLimit = new WorldRateLimitOptions { MessagesPerSecond = 1, MessageBurst = 2, MaxViolations = 3 } };
        var channel = new UdpChannel(1, s_key, new FakeSession(), options, new Capture(), 0);
        var results = Enumerable.Range(1, 6).Select(i => channel.TryReceive(Datagram(1, (uint)i), Header(Datagram(1, (uint)i)), Address(1), 0)).ToArray();
        Assert.Equal(
            [UdpReceiveResult.Ok, UdpReceiveResult.Ok, UdpReceiveResult.RateLimited, UdpReceiveResult.RateLimited, UdpReceiveResult.RateLimited, UdpReceiveResult.Abusive],
            results);
    }

    // ── 존 ──

    [Fact]
    public void Updates_use_tcp_until_the_client_confirms_the_appear_then_udp()
    {
        var w = new World();
        var a = w.Join(20, 20);
        var b = w.Join(24, 20);
        a.Hello();
        w.Zone.RunTick();
        a.Ack(); // 서버의 답을 받았다 → UDP 활성. 그러나 b 의 나타남을 적용했다고는 아직 알리지 않았다 (신뢰 틱 0)
        a.Session.Clear();
        w.Walk(b, 24.3f);
        Assert.Contains(a.Session.Of<AoiUpdate>(), u => u.Updates.Any(d => d.Id == b.Id));
        Assert.DoesNotContain(a.Take(), m => m is AoiUpdate);

        a.ReliableTick = w.Zone.Tick;
        a.Ack();
        a.Session.Clear();
        w.Walk(b, 24.6f);
        Assert.Empty(a.Session.Of<AoiUpdate>());
        var delta = Assert.Single(a.Take().OfType<AoiUpdate>()).Updates.Single();
        Assert.Equal(b.Id, delta.Id);
        Assert.NotNull(delta.X);
        Assert.Null(delta.Z); // 안 바뀐 필드는 싣지 않는다
    }

    [Fact]
    public void Lost_fields_ride_along_until_acknowledged_and_are_resent_when_nothing_changes()
    {
        var (w, a, b) = Active();

        w.Walk(b, 24.3f, yaw: 9); // 잃었다: X · Yaw
        a.Drop();
        w.Walk(b, 24.6f, yaw: 9); // X 만 바뀌었지만 확인되지 않은 Yaw 도 함께
        var delta = Assert.Single(a.Take().OfType<AoiUpdate>()).Updates.Single();
        Assert.Equal((byte)9, delta.Yaw);
        Assert.NotNull(delta.X);

        // 이것도 잃었고 b 는 멈췄다 → 250ms(5틱) 뒤 같은 값을 다시
        var resent = -1;
        for (var i = 1; i <= 8 && resent < 0; i++)
        {
            w.Zone.RunTick();
            if (a.Take(accept: false).OfType<AoiUpdate>().Any(u => u.Updates.Any(d => d.Id == b.Id && d.Yaw == 9 && d.X == delta.X)))
            {
                resent = i;
            }
        }

        // 공격 동작 → 서기처럼 다른 변화가 끼지 않았다면 정확히 5틱
        Assert.InRange(resent, 1, 5);

        // 받았다고 확인하면 더는 보내지 않는다
        w.Zone.RunTick();
        for (var i = 0; i < 6; i++)
        {
            a.Take();
            a.Ack();
            w.Zone.RunTick();
        }

        a.Take();
        for (var i = 0; i < 20; i++)
        {
            a.Ack();
            w.Zone.RunTick();
            Assert.DoesNotContain(a.Take(), m => m is AoiUpdate);
        }
    }

    [Fact]
    public void Silence_falls_back_to_tcp_with_everything_unconfirmed_and_recovers()
    {
        var (w, a, b) = Active();
        a.Session.Clear();
        w.Walk(b, 24.3f, yaw: 77);
        a.Drop();
        for (var i = 0; i < 40; i++) // 1.5초 = 30틱
        {
            w.Zone.RunTick();
            a.Drop();
        }

        var delta = Assert.Single(a.Session.Of<AoiUpdate>().SelectMany(u => u.Updates), d => d.Id == b.Id);
        Assert.Equal((byte)77, delta.Yaw);
        Assert.NotNull(delta.X);

        // 다시 통한다
        a.Hello();
        w.Zone.RunTick();
        a.Take();
        a.Ack();
        a.Session.Clear();
        w.Walk(b, 24.6f, yaw: 78);
        Assert.Contains(a.Take().OfType<AoiUpdate>(), u => u.Updates.Any(d => d.Yaw == 78));
        Assert.Empty(a.Session.Of<AoiUpdate>());
    }

    [Fact]
    public void Idle_channel_sends_keepalives()
    {
        var (w, a, _) = Active();
        a.Take();
        var datagrams = 0;
        for (var i = 0; i < 40; i++)
        {
            w.Zone.RunTick();
            datagrams += a.Output.Count;
            a.Take();
            a.Ack();
        }

        Assert.InRange(datagrams, 3, 6); // 2초 동안 500ms 마다
        Assert.DoesNotContain(a.Session.Of<AoiUpdate>(), u => u.Updates.Count > 0);
    }

    [Fact]
    public void Corrections_go_both_ways_and_a_repeated_input_repeats_the_same_answer()
    {
        var (w, a, _) = Active();
        a.Session.Clear();
        w.Move(a, 1, 20.3f, 20);
        w.Zone.RunTick();
        Assert.False(a.Take().OfType<MoveAck>().Single().Corrected);
        Assert.Empty(a.Session.Of<MoveAck>()); // 평범한 확인은 UDP 만

        w.Move(a, 2, 120, 120); // 너무 멀다
        w.Zone.RunTick();
        a.Drop(); // UDP 확인을 잃어도
        Assert.True(a.Session.Single<MoveAck>().Corrected); // TCP 로도 온다

        w.Move(a, 2, 120, 120); // 확인을 못 받은 클라이언트가 다시 보낸다
        w.Zone.RunTick();
        var again = a.Take().OfType<MoveAck>().Single();
        Assert.Equal(2, again.Seq);
        Assert.True(again.Corrected); // 보정이었다는 것이 사라지지 않는다

        w.Move(a, 1, 20.3f, 20); // 더 오래된 입력은 답하지 않는다
        w.Zone.RunTick();
        Assert.Empty(a.Take().OfType<MoveAck>());
    }

    [Fact]
    public void Lost_answer_is_sent_again_over_udp_while_the_channel_lives()
    {
        // 클라이언트는 이 입력을 TCP 로 보냈을 수 있다 (UDP 가 끊겼다고 먼저 판단) — 그러면 다시 보내지 않으므로 서버가 챙긴다
        var (w, a, _) = Active();
        w.Move(a, 1, 20.3f, 20);
        w.Zone.RunTick();
        a.Drop();
        var answers = new List<MoveAck>();
        for (var i = 0; i < 8; i++)
        {
            w.Zone.RunTick();
            answers.AddRange(a.Take().OfType<MoveAck>());
            a.Ack();
        }

        Assert.Equal((1, false), (Assert.Single(answers).Seq, answers[0].Corrected)); // 확인된 뒤에는 되풀이하지 않는다
        Assert.Empty(a.Session.Of<MoveAck>());
    }

    [Fact]
    public void Lost_answer_goes_over_tcp_when_the_channel_dies()
    {
        var (w, a, _) = Active();
        w.Move(a, 1, 20.3f, 20);
        for (var i = 0; i < 40; i++) // 1.5초 = 30틱
        {
            w.Zone.RunTick();
            a.Drop();
        }

        Assert.Equal(1, a.Session.Single<MoveAck>().Seq);
    }

    [Fact]
    public void Crowds_are_split_into_datagrams_that_fit_the_mtu()
    {
        var w = new World(npcs: 400, size: 64, view: 64);
        var a = w.Join(20, 20);
        a.Activate();
        for (var i = 0; i < 40; i++)
        {
            a.ReliableTick = w.Zone.Tick;
            a.Take();
            a.Ack();
            w.Zone.RunTick();
        }

        a.Take();
        a.Session.Clear();
        var most = 0;
        var ids = new HashSet<uint>();
        for (var i = 0; i < 4; i++)
        {
            w.Zone.RunTick();
            most = Math.Max(most, a.Output.Count);
            Assert.All(a.Output.Datagrams, d => Assert.InRange(d.Length, WorldDatagram.Overhead, WorldDatagram.MaxSize));
            ids.UnionWith(a.Take().OfType<AoiUpdate>().SelectMany(u => u.Updates).Select(d => d.Id));
            a.Ack();
        }

        Assert.InRange(most, 2, 5); // 예산 4096바이트
        Assert.InRange(ids.Count, 380, 400);
        Assert.Empty(a.Session.Of<AoiUpdate>().SelectMany(u => u.Updates));
    }

    [Fact]
    public void Ticks_with_udp_do_not_allocate()
    {
        var w = new World(npcs: 100);
        var clients = Enumerable.Range(0, 20).Select(i => w.Join(20 + i, 30)).ToArray();
        foreach (var c in clients)
        {
            c.Session.Record = false;
            c.Output.Keep = false;
            c.Activate();
        }

        void Round(ushort seq)
        {
            foreach (var c in clients)
            {
                c.ReliableTick = w.Zone.Tick;
                c.AckLatest();
                w.Move(c, seq, c.StartX + (seq % 2) * 0.2f, 30);
            }
        }

        for (ushort i = 1; i <= 200; i++)
        {
            Round(i);
            w.Zone.RunTick();
        }

        long allocated = 0;
        for (ushort i = 201; i <= 300; i++)
        {
            Round(i);
            var before = GC.GetAllocatedBytesForCurrentThread();
            w.Zone.RunTick();
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.All(clients, c => Assert.True(c.Output.Sent > 200));
        Assert.Equal(0, allocated);
    }

    // ── 도우미 ──

    private static (World World, Client A, Client B) Active()
    {
        var w = new World();
        var a = w.Join(20, 20);
        var b = w.Join(24, 20);
        a.Activate();
        a.Take();
        a.Ack();
        a.Session.Clear();
        return (w, a, b);
    }

    private static SocketAddress Address(int port) => new IPEndPoint(IPAddress.Loopback, port).Serialize();

    private static byte[] Datagram(uint channel, uint seq, uint ack = 0, uint bits = 0, uint reliable = 0, byte[]? key = null)
    {
        var datagram = new byte[WorldDatagram.Overhead];
        WorldDatagram.WriteHeader(datagram, new WorldDatagramHeader { Direction = WorldDatagram.ToServer, ChannelId = channel, Sequence = seq, Ack = ack, AckBits = bits, ReliableTick = reliable });
        using var signer = new WorldDatagramSigner(key ?? s_key);
        signer.Sign(datagram);
        return datagram;
    }

    private static WorldDatagramHeader Header(byte[] datagram)
    {
        Assert.True(WorldDatagram.TryReadHeader(datagram, WorldDatagram.ToServer, out var header));
        return header;
    }

    private static UdpReceiveResult Receive(UdpChannel channel, byte[] datagram, SocketAddress from) =>
        channel.TryReceive(datagram, Header(datagram), from, Stopwatch.GetTimestamp());

    /// <summary>존이 내보낸 데이터그램을 잡아 둔다.</summary>
    private sealed class Capture : IUdpOutput
    {
        private readonly Stack<byte[]> _pool = new();

        public List<byte[]> Datagrams { get; } = [];

        public bool Keep { get; set; } = true;

        public int Count => Datagrams.Count;

        public int Sent { get; private set; }

        public uint LastSequence { get; private set; }

        public byte[] Rent() => _pool.TryPop(out var b) ? b : new byte[WorldDatagram.MaxSize];

        public void Return(byte[] buffer) => _pool.Push(buffer);

        public void Enqueue(UdpChannel channel, byte[] buffer, int length)
        {
            Sent++;
            WorldDatagram.TryReadHeader(buffer.AsSpan(0, length), WorldDatagram.ToClient, out var header);
            LastSequence = header.Sequence;
            if (Keep)
            {
                Datagrams.Add(buffer.AsSpan(0, length).ToArray());
            }

            Return(buffer);
        }
    }

    private sealed class World
    {
        public World(int npcs = 0, int size = 256, float view = 32)
        {
            Zone = new Zone(new ZoneId(1, 1), new ZoneDefinition { MapId = 1, Width = size, Height = size, ViewRadius = view, MaxSpeed = 7, TickRate = 20, Npcs = npcs }, Options, 7);
            Zone.OpenUdp = session =>
            {
                var output = new Capture();
                var channel = new UdpChannel(1, s_key, session, Options, output, Stopwatch.GetTimestamp());
                _opened = (channel, output);
                return channel;
            };
        }

        private (UdpChannel, Capture) _opened;

        public WorldOptions Options { get; } = new() { RateLimit = new WorldRateLimitOptions { Enabled = false } };

        public Zone Zone { get; }

        public Client Join(float x, float z)
        {
            var session = new FakeSession();
            Zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Join, Session = session });
            Zone.RunTick();
            Zone.Teleport(session.Id, x, z);
            Zone.RunTick();
            Zone.RunTick();
            session.Clear();
            Assert.True(Zone.TryGetPlayer(session.Id, out var slot));
            return new Client(this, session, _opened.Item1, _opened.Item2, Zone.Store.Ids[slot], x);
        }

        public void Move(Client c, ushort seq, float x, float z, byte yaw = 0) => Zone.TryEnqueue(ZoneCommand.Move(c.Session, new MoveInput
        {
            Seq = seq, X = Q16.Encode(x, 0, Zone.Definition.Width), Z = Q16.Encode(z, 0, Zone.Definition.Height), Yaw = yaw,
        }));

        /// <summary>한 걸음 + 틱 하나.</summary>
        public void Walk(Client c, float x, byte yaw = 0)
        {
            Move(c, ++c.Seq, x, 20, yaw);
            Zone.RunTick();
        }
    }

    private sealed class Client(World world, FakeSession session, UdpChannel channel, Capture output, uint id, float startX)
    {
        private readonly SocketAddress _address = Address(5000);
        private WorldDatagramWindow _window;
        private uint _sent;

        public FakeSession Session => session;

        public Capture Output => output;

        public uint Id => id;

        public float StartX => startX;

        public ushort Seq { get; set; }

        public uint ReliableTick { get; set; }

        public void Hello() => Ack();

        /// <summary>받은 것(<see cref="Take"/>)을 확인해 준다.</summary>
        public void Ack() => Assert.Equal(UdpReceiveResult.Ok, Receive(channel, Datagram(1, ++_sent, _window.Latest, _window.Bits, ReliableTick), _address));

        public void AckLatest() => Assert.Equal(UdpReceiveResult.Ok, Receive(channel, Datagram(1, ++_sent, output.LastSequence, uint.MaxValue, ReliableTick), _address));

        /// <summary>나타남까지 모두 적용한 활성 상태로.</summary>
        public void Activate()
        {
            Hello();
            world.Zone.RunTick();
            Take();
            ReliableTick = world.Zone.Tick;
            AckLatest();
            world.Zone.RunTick();
        }

        /// <summary>온 데이터그램을 읽고 비운다. accept = 받은 것으로 친다 (다음 <see cref="Ack"/> 에 실린다).</summary>
        public List<IWorldMessage> Take(bool accept = true)
        {
            var messages = new List<IWorldMessage>();
            foreach (var datagram in output.Datagrams)
            {
                Assert.True(WorldDatagram.TryReadHeader(datagram, WorldDatagram.ToClient, out var header));
                if (accept)
                {
                    Assert.True(_window.TryAccept(header.Sequence));
                }

                var frames = WorldDatagram.Frames(datagram);
                while (WorldFrame.TryRead(ref frames, WorldFrame.MaxLength, out var messageId, out var body, out _))
                {
                    IWorldMessage message = messageId == WorldMessageIds.MoveAck ? new MoveAck() : new AoiUpdate();
                    var reader = new WorldReader(body);
                    message.Read(ref reader);
                    reader.EnsureEnd();
                    messages.Add(message);
                }

                Assert.True(frames.IsEmpty);
            }

            output.Datagrams.Clear();
            return messages;
        }

        /// <summary>온 데이터그램을 모두 잃는다.</summary>
        public void Drop() => output.Datagrams.Clear();
    }
}
