using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

using ACE.Common.Cryptography;
using ACE.Server.Network;
using ACE.Server.Network.Enum;
using ACE.Server.Network.GameMessages;
using ACE.Server.Network.Packets;

/// <summary>
/// What it costs the real session to take messages and send them (EnqueueSend with a ready array, then Update): the
/// bytes allocated on the thread, the time with the send to a loopback socket in it, and the bytes a packet keeps
/// alive while it waits in the cache for a retransmission.
/// The messages are made once and enqueued again every time, so their own cost is not in the figures.
/// </summary>
static class Alloc
{
    static readonly double Ticks = 199_999_990.5;

    sealed class Target
    {
        public Session Session;
        public NetworkSession Net;
        public Socket Socket;
        public ushort ClientId;
        public uint ClientSequence = 1;
        public readonly byte[] Buffer = new byte[65536];
        public long Datagrams;

        public void Drain()
        {
            while (Socket.Available > 0)
            {
                Socket.Receive(Buffer);
                Datagrams++;
            }
        }

        public void Inbound(uint flags, uint sequence, ReadOnlySpan<byte> body)
        {
            var b = new byte[Wire.HeaderSize + body.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(b, sequence);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), flags);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 0xBADD70DD);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), ClientId);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16), (ushort)body.Length);
            body.CopyTo(b.AsSpan(Wire.HeaderSize));
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), Wire.Hash32(b.AsSpan(0, Wire.HeaderSize)) + Wire.Hash32(body));

            var packet = new ClientPacket();
            if (!packet.Unpack(b, b.Length))
                throw new InvalidOperationException("the rig made a client packet that does not unpack");
            Net.ProcessPacket(packet);
        }

        /// <summary>The client has everything: the cache of sent packets empties</summary>
        public void AckAll()
        {
            Span<byte> body = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(body, Net.ConnectionData.PacketSequence.CurrentValue + 1);
            Inbound(Wire.Ack, ClientSequence, body);
        }

        public void Echo()
        {
            Span<byte> body = stackalloc byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(body, 12.5f);
            Inbound(Wire.EchoRequest, ++ClientSequence, body);
        }
    }

    static Target NewTarget(ulong seed)
    {
        var rng = new Rng(seed);
        var t = new Target { ClientId = (ushort)rng.Between(1, 60000) };
        t.Socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        t.Socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        t.Socket.ReceiveBufferSize = 4 << 20;

        var serverSeed = new byte[4];
        var clientSeed = new byte[4];
        rng.Fill(serverSeed);
        rng.Fill(clientSeed);
        t.Session = new Session(Rig.ListenerA, (IPEndPoint)t.Socket.LocalEndPoint, t.ClientId, (ushort)rng.Between(1, 60000));
        t.Net = t.Session.Network;
        t.Net.ConnectionData.IssacServer = new ISAAC((byte[])serverSeed.Clone());
        t.Net.ConnectionData.CryptoClient = new CryptoSystem((byte[])clientSeed.Clone());

        t.Net.EnqueueSend(new PacketOutboundConnectRequest(Ticks, rng.Next(), t.ClientId, serverSeed, clientSeed));
        t.Session.State = SessionState.AuthConnected;
        Rig.Gates(t.Net, true, false, false, false, Ticks);
        t.Net.Update();
        t.Drain();
        return t;
    }

    static GameMessage[] Messages(Rng rng, params int[] sizes)
    {
        var list = new GameMessage[sizes.Length];
        for (var i = 0; i < sizes.Length; i++)
        {
            var body = new byte[sizes[i]];
            rng.Fill(body);
            list[i] = RigMessage.Make(1, body);
        }
        return list;
    }

    public static int Run(string dir, int iterations)
    {
        var server = Path.Combine(dir, "ACE.Server.dll");
        Console.WriteLine($"build      {server}  ({File.GetLastWriteTime(server):yyyy-MM-dd HH:mm:ss})");
        Console.WriteLine($"each line  {iterations} times EnqueueSend + Update on one session after 20,000 to warm up; the client acks everything every 32 updates");
        Console.WriteLine();
        Console.WriteLine($"{"one EnqueueSend + Update sends",-46} {"datagrams",9} {"B allocated",12} {"ns",8}   {"B kept a cached packet",22}");

        var rng = new Rng(20261213);
        Measure("1 message of 60 B", iterations, Messages(rng, 60));
        Measure("1 message of 200 B", iterations, Messages(rng, 200));
        Measure("6 messages of 20 to 60 B", iterations, Messages(rng, 20, 28, 36, 44, 52, 60));
        Measure("30 messages of 40 B", iterations, Messages(rng, Enumerable.Repeat(40, 30).ToArray()));
        Measure("100 messages of 40 B", iterations / 4, Messages(rng, Enumerable.Repeat(40, 100).ToArray()));
        Measure("1 message of 1,500 B and 3 of 30 to 50 B", iterations, Messages(rng, 1500, 30, 40, 50));
        Measure("1 message of 20,000 B", iterations / 10, Messages(rng, 20000));
        Measure("an ack and an echo response, no message", iterations, Array.Empty<GameMessage>(), ackAndEcho: true);
        return 0;
    }

    static void Measure(string name, int iterations, GameMessage[] messages, bool ackAndEcho = false)
    {
        var t = NewTarget(77);

        void Step(ref long allocated, ref long time)
        {
            if (ackAndEcho) t.Echo();
            Rig.Gates(t.Net, true, ackAndEcho, false, false, Ticks);

            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            if (messages.Length > 0) t.Net.EnqueueSend(messages);
            t.Net.Update();
            time += Stopwatch.GetTimestamp() - start;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        long ignoredBytes = 0, ignoredTime = 0;
        for (var i = 0; i < 20000; i++)
        {
            Step(ref ignoredBytes, ref ignoredTime);
            if ((i & 31) == 31) { t.Drain(); t.AckAll(); }
        }
        t.Drain();
        t.AckAll();
        t.Datagrams = 0;

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long allocated = 0, time = 0;
        for (var i = 0; i < iterations; i++)
        {
            Step(ref allocated, ref time);
            if ((i & 31) == 31) { t.Drain(); t.AckAll(); }
        }
        t.Drain();
        t.AckAll();
        var datagrams = t.Datagrams;

        // What the cache keeps: the same updates with no ack from the client, so every packet stays
        const int kept = 4096;
        var keptUpdates = Math.Max(1, (int)(kept / Math.Max(1.0, (double)datagrams / iterations)));
        var heapBefore = GC.GetTotalMemory(true);
        var sequenceBefore = t.Net.ConnectionData.PacketSequence.CurrentValue;
        for (var i = 0; i < keptUpdates; i++)
        {
            Step(ref ignoredBytes, ref ignoredTime);
            if ((i & 31) == 31) t.Drain();
        }
        t.Drain();
        var heapAfter = GC.GetTotalMemory(true);
        var cached = t.Net.ConnectionData.PacketSequence.CurrentValue - sequenceBefore;
        GC.KeepAlive(t);

        Console.WriteLine($"{name,-46} {(double)datagrams / iterations,9:F2} {(double)allocated / iterations,12:F1} {Stopwatch.GetElapsedTime(0, time).TotalNanoseconds / iterations,8:F0}   {(cached > 0 ? ((double)(heapAfter - heapBefore) / cached).ToString("F0") : "-"),22}");

        t.Net.ReleaseResources();
        t.Socket.Dispose();
    }
}
