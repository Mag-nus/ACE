using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

using ACE.Common.Cryptography;
using ACE.Server.Network;
using ACE.Server.Network.Enum;
using ACE.Server.Network.GameMessages;
using ACE.Server.Network.Packets;

/// <summary>
/// The threads of a running server on each session at once: one that calls Update, three that enqueue messages, one
/// that enqueues the same message object to every session, and one that is the client. The client checks every
/// datagram as the single-threaded run does, and sends acks, echo requests and requests for retransmission through
/// ProcessPacket while Update runs.
///
/// There is no dump to compare, because the threads interleave differently on every run. It passes when every
/// datagram is valid, every message arrives whole and once, and every retransmission is the packet first sent.
/// </summary>
static class Stress
{
    /// <summary>Producers wait above this, so that the client's socket buffer cannot overflow and lose a datagram</summary>
    const int MaxOutstandingBytes = 600_000;

    /// <summary>More packets than the client's socket buffer can hold</summary>
    const uint KeptFirsts = 16384;

    // Not a constant: the cast to the header's 16 bits is then the runtime's, as in the server
    static readonly double Ticks = 199_999_990.5;

    static volatile bool producing = true, running = true;
    static int failCount;
    static readonly ConcurrentQueue<string> fails = new();

    static readonly ConcurrentDictionary<string, int> failKinds = new();

    static void Fail(Client c, string text)
    {
        failKinds.AddOrUpdate(System.Text.RegularExpressions.Regex.Replace(text, "[0-9]+", "#"), 1, (_, n) => n + 1);
        if (Interlocked.Increment(ref failCount) <= 12)
            fails.Enqueue($"[session {c.Index}] {text}");
    }

    sealed class Client
    {
        public int Index;
        public Session Session;
        public NetworkSession Net;
        public Socket Socket;
        public ISAAC Keys;
        public ushort ClientId, ServerId;
        /// <summary>Message id to its length, from the moment before it is enqueued until the client has it whole</summary>
        public readonly ConcurrentDictionary<ulong, int> Outstanding = new();
        public long OutstandingBytes;
        public long Datagrams, Bytes, Messages, Fragments, Retransmits, Refusals, NaksSent, AcksSent, EchoesSent, Updates;
    }

    sealed class Partial
    {
        public readonly byte[][] Parts;
        public int Left;
        public Partial(int count) { Parts = new byte[count][]; Left = count; }
    }

    // A message says what it is: its id, its length, and bytes that follow from the id
    static RigMessage Make(ulong id, int group, int size)
    {
        var body = new byte[size];
        BinaryPrimitives.WriteUInt64LittleEndian(body, id);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), size);
        new Rng(id).Fill(body.AsSpan(12));
        // a stream, a stream with a capacity, and two in four built before the constructor (where the build has that)
        return RigMessage.Make(group, body, (id & 3) switch { 0 => 0, 1 => 1, _ => 3 }, size);
    }

    static ulong Id(int thread, int group, ulong counter) => ((ulong)thread << 48) | ((ulong)group << 40) | counter;

    static int Size(Rng r)
    {
        var roll = r.Below(100);
        return roll < 60 ? r.Between(12, 80) : roll < 85 ? r.Between(81, 447) : roll < 90 ? 448 * r.Between(1, 3) : roll < 98 ? r.Between(449, 2000) : r.Between(2001, 9000);
    }

    public static int Run(string dir, int seconds, int sessions, ulong seed)
    {
        Rig.SetTicks(Ticks);

        var clients = new Client[sessions];
        for (var i = 0; i < sessions; i++)
        {
            var rng = new Rng(seed * 7919 + (ulong)i);
            var c = clients[i] = new Client { Index = i, ClientId = (ushort)rng.Between(1, 60000), ServerId = (ushort)rng.Between(1, 60000) };
            c.Socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            c.Socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            c.Socket.ReceiveBufferSize = 4 << 20;

            var serverSeed = new byte[4];
            var clientSeed = new byte[4];
            rng.Fill(serverSeed);
            rng.Fill(clientSeed);
            c.Session = new Session(Rig.ListenerA, (IPEndPoint)c.Socket.LocalEndPoint, c.ClientId, c.ServerId);
            c.Net = c.Session.Network;
            c.Net.ConnectionData.IssacServer = new ISAAC((byte[])serverSeed.Clone());
            c.Net.ConnectionData.CryptoClient = new CryptoSystem((byte[])clientSeed.Clone());
            c.Keys = new ISAAC((byte[])serverSeed.Clone());

            c.Net.EnqueueSend(new PacketOutboundConnectRequest(Ticks, rng.Next(), c.ClientId, serverSeed, clientSeed));
            c.Session.State = SessionState.AuthConnected;
            c.Net.sendResync = true;
        }

        var threads = new List<Thread>();
        var producers = new List<Thread>();
        void Start(List<Thread> list, string name, Action body)
        {
            var t = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { Interlocked.Increment(ref failCount); fails.Enqueue($"{name} threw {ex}"); }
            }) { Name = name, IsBackground = true };
            list.Add(t);
            t.Start();
        }

        foreach (var c in clients)
        {
            Start(threads, $"client {c.Index}", () => ClientLoop(c, seed));
            Start(threads, $"tick {c.Index}", () => TickLoop(c));
            for (var p = 0; p < 3; p++)
            {
                var thread = c.Index * 4 + p + 1;
                Start(producers, $"producer {thread}", () => ProduceLoop(c, thread, seed));
            }
        }
        Start(producers, "broadcast", () => BroadcastLoop(clients, seed));

        Thread.Sleep(seconds * 1000);
        producing = false;
        foreach (var t in producers) t.Join();

        // What is still queued or in flight
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (clients.Any(c => !c.Outstanding.IsEmpty) && wait.Elapsed.TotalSeconds < 20)
            Thread.Sleep(10);
        Thread.Sleep(200);
        running = false;
        foreach (var t in threads) t.Join();

        foreach (var c in clients)
            if (!c.Outstanding.IsEmpty)
                Fail(c, $"{c.Outstanding.Count} messages never arrived whole");

        var server = Path.Combine(dir, "ACE.Server.dll");
        Console.WriteLine($"build      {server}  ({File.GetLastWriteTime(server):yyyy-MM-dd HH:mm:ss})");
        Console.WriteLine($"stress     {sessions} sessions for {seconds} s, seed {seed}: on each, one thread in Update, three enqueueing, one client; one more enqueueing to all");
        Console.WriteLine($"updates    {clients.Sum(c => c.Updates)}");
        Console.WriteLine($"datagrams  {clients.Sum(c => c.Datagrams)} ({clients.Sum(c => c.Bytes)} bytes)");
        Console.WriteLine($"messages   {clients.Sum(c => c.Messages)} in {clients.Sum(c => c.Fragments)} fragments");
        Console.WriteLine($"client     {clients.Sum(c => c.NaksSent)} requests for retransmission, {clients.Sum(c => c.AcksSent)} acks, {clients.Sum(c => c.EchoesSent)} echo requests");
        Console.WriteLine($"retransmit {clients.Sum(c => c.Retransmits)} sent, {clients.Sum(c => c.Refusals)} refusals");
        Console.WriteLine($"kind 3     {(RigMessage.HasBuilt ? "messages built before their constructor" : "stream messages (the rig was not compiled with -p:Built=true)")}");
        Console.WriteLine(failCount == 0 ? "RESULT     every datagram passed, every message arrived" : $"RESULT     {failCount} FAILURES");
        foreach (var kind in failKinds.OrderByDescending(kv => kv.Value))
            Console.WriteLine($"  {kind.Value,8} x {kind.Key}");
        foreach (var f in fails)
            Console.WriteLine("  " + f);

        return failCount == 0 ? 0 : 1;
    }

    static void TickLoop(Client c)
    {
        for (long i = 0; running; i++)
        {
            Rig.StressGates(c.Net, i % 64 == 0, i % 256 == 0);
            c.Net.Update();
            c.Updates++;
            if ((i & 7) == 0) Thread.Yield();
        }
    }

    static void ProduceLoop(Client c, int thread, ulong seed)
    {
        var rng = new Rng(seed * 104729 + (ulong)thread);
        ulong counter = 0;
        while (producing)
        {
            if (Interlocked.Read(ref c.OutstandingBytes) > MaxOutstandingBytes)
            {
                Thread.Yield();
                continue;
            }

            var list = new GameMessage[rng.Between(1, 6)];
            for (var i = 0; i < list.Length; i++)
            {
                var group = rng.Chance(20) ? 9 : rng.Between(1, 11);
                var size = Size(rng);
                var id = Id(thread, group, ++counter);
                c.Outstanding[id] = size;
                Interlocked.Add(ref c.OutstandingBytes, size);
                list[i] = Make(id, group, size);
            }

            if (rng.Chance(20))
                c.Net.EnqueueSend(new List<GameMessage>(list));
            else
                c.Net.EnqueueSend(list);
        }
    }

    static void BroadcastLoop(Client[] clients, ulong seed)
    {
        var rng = new Rng(seed * 15485863);
        ulong counter = 0;
        while (producing)
        {
            if (clients.Any(c => Interlocked.Read(ref c.OutstandingBytes) > MaxOutstandingBytes))
            {
                Thread.Yield();
                continue;
            }

            var group = rng.Between(1, 11);
            var size = Size(rng);
            var id = Id(0, group, ++counter);
            var message = Make(id, group, size);
            // One in four has its Data read while sessions may be sending it: a built message gets its stream then
            var readData = rng.Chance(25);
            foreach (var c in clients)
            {
                c.Outstanding[id] = size;
                Interlocked.Add(ref c.OutstandingBytes, size);
                c.Net.EnqueueSend(message);
                if (readData && c == clients[0])
                    GC.KeepAlive(message.Data);
            }
        }
    }

    static void Inbound(Client c, uint flags, uint sequence, ReadOnlySpan<byte> body)
    {
        var b = new byte[Wire.HeaderSize + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 0xBADD70DD);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), c.ClientId);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16), (ushort)body.Length);
        body.CopyTo(b.AsSpan(Wire.HeaderSize));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), Wire.Hash32(b.AsSpan(0, Wire.HeaderSize)) + Wire.Hash32(body));

        var packet = new ClientPacket();
        if (!packet.Unpack(b, b.Length))
            throw new InvalidOperationException("the rig made a client packet that does not unpack");
        c.Net.ProcessPacket(packet);
    }

    static void ClientLoop(Client c, ulong seed)
    {
        var rng = new Rng(seed * 611953 + (ulong)c.Index);
        var buffer = new byte[65536];
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        var firsts = new Dictionary<uint, List<Wire.Parsed>>();
        var partial = new Dictionary<uint, Partial>();
        var packetSequence = uint.MaxValue;
        uint clientSequence = 1, acked = 0;
        var untilAction = 20;
        Span<byte> body = stackalloc byte[4 + 4 * 4];

        while (running)
        {
            if (!c.Socket.Poll(50_000, SelectMode.SelectRead))
                continue;

            var length = c.Socket.ReceiveFrom(buffer, ref from);
            var data = buffer.AsSpan(0, length).ToArray();
            var p = Wire.Parse(data);
            c.Datagrams++;
            c.Bytes += length;

            if (p.Error != null) { Fail(c, $"packet {p.Sequence}: {p.Error}"); continue; }
            if (p.Id != c.ServerId || p.Iteration != 1) Fail(c, $"packet {p.Sequence}: id {p.Id}, iteration {p.Iteration}");

            if (p.Has(Wire.Retransmission))
            {
                c.Retransmits++;
                if (!(firsts.TryGetValue(p.Sequence, out var sent) && sent.Any(first => Wire.AsRetransmission(first).AsSpan().SequenceEqual(data))))
                    Fail(c, $"packet {p.Sequence}: the retransmission is not a packet first sent with that sequence, flagged and summed again with its key");
                continue;
            }

            if (p.Time != (ushort)Ticks) Fail(c, $"packet {p.Sequence}: time {p.Time}");

            if (p.Has(Wire.Encrypted))
            {
                if (p.Checksum != p.HeaderHash + (p.PayloadHash ^ c.Keys.Next()))
                    Fail(c, $"packet {p.Sequence}: the checksum is not the one the client's next key gives");
            }
            else if (p.Checksum != p.HeaderHash + p.PayloadHash)
                Fail(c, $"packet {p.Sequence}: the plain checksum is wrong");

            uint expected;
            if (p.Flags == Wire.Ack || p.Has(Wire.Nak) || p.Has(Wire.Reject))
                expected = packetSequence;
            else
            {
                if (p.Has(Wire.Encrypted) && packetSequence == 0) packetSequence = 1;
                expected = unchecked(++packetSequence);
            }
            if (p.Sequence != expected) Fail(c, $"packet sequence {p.Sequence}, expected {expected}");

            if (p.Has(Wire.Ack) && p.AckValue > clientSequence) Fail(c, $"packet {p.Sequence}: acks {p.AckValue}, the client has sent {clientSequence}");
            if (p.Has(Wire.Reject)) c.Refusals++;

            if (!firsts.TryGetValue(p.Sequence, out var list))
                firsts[p.Sequence] = list = new List<Wire.Parsed>(1);
            list.Add(p);

            foreach (var f in p.Frags)
            {
                c.Fragments++;
                if (!partial.TryGetValue(f.Sequence, out var m))
                    partial[f.Sequence] = m = new Partial(f.Count);
                if (m.Parts.Length != f.Count || m.Parts[f.Index] != null)
                {
                    Fail(c, $"packet {p.Sequence}: fragment {f.Index} of {f.Count} of message {f.Sequence} a second time, or with another count");
                    continue;
                }
                if (f.Index < f.Count - 1 && f.Length != Wire.FragmentData)
                    Fail(c, $"packet {p.Sequence}: fragment {f.Index} of {f.Count} carries {f.Length} bytes");
                m.Parts[f.Index] = data.AsSpan(f.Offset, f.Length).ToArray();
                if (--m.Left > 0)
                    continue;

                partial.Remove(f.Sequence);
                var whole = m.Parts.Length == 1 ? m.Parts[0] : m.Parts.SelectMany(part => part).ToArray();
                var id = whole.Length >= 12 ? BinaryPrimitives.ReadUInt64LittleEndian(whole) : 0;
                var check = new byte[Math.Max(whole.Length - 12, 0)];
                new Rng(id).Fill(check);
                if (whole.Length < 12 || BinaryPrimitives.ReadInt32LittleEndian(whole.AsSpan(8)) != whole.Length || !whole.AsSpan(12).SequenceEqual(check))
                    Fail(c, $"message {f.Sequence} ({whole.Length} bytes) is not a message that was enqueued");
                else if ((int)((id >> 40) & 0xFF) != f.Queue)
                    Fail(c, $"message {f.Sequence} arrived for queue {f.Queue}");
                else if (!c.Outstanding.TryRemove(id, out var size))
                    Fail(c, $"message {f.Sequence} arrived a second time");
                else
                {
                    Interlocked.Add(ref c.OutstandingBytes, -size);
                    c.Messages++;
                }
            }

            // The client's side, on this thread as on the server's receive thread
            if (--untilAction > 0)
                continue;
            untilAction = rng.Between(5, 40);

            var last = packetSequence == uint.MaxValue ? 0 : packetSequence;
            switch (rng.Below(10))
            {
                case 0: case 1: case 2:
                    Inbound(c, 0, ++clientSequence, default);
                    break;
                case 3: case 4:
                    BinaryPrimitives.WriteSingleLittleEndian(body, rng.Below(100000) / 16f);
                    Inbound(c, Wire.EchoRequest, ++clientSequence, body.Slice(0, 4));
                    c.EchoesSent++;
                    break;
                case 5: case 6:
                    // A client acks what it has, and asks again only for what is above that
                    if (last > 80)
                    {
                        acked = last - 64;
                        BinaryPrimitives.WriteUInt32LittleEndian(body, acked);
                        Inbound(c, Wire.Ack, clientSequence, body.Slice(0, 4));
                        c.AcksSent++;
                        // A retransmission waits in the socket's buffer behind everything sent before it, and the client may
                        // have acked far past it when it gets there. So the first transmissions are kept well beyond the ack.
                        if (last > KeptFirsts)
                            foreach (var key in firsts.Keys.Where(k => k < last - KeptFirsts).ToList())
                                firsts.Remove(key);
                    }
                    break;
                default:
                    if (last > acked + 2 && last > 4)
                    {
                        var n = rng.Between(1, 4);
                        BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)n);
                        for (var i = 0; i < n; i++)
                            BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(4 + 4 * i), last - (uint)rng.Below((int)Math.Min(last - Math.Max(acked, 2), 48)));
                        Inbound(c, Wire.Nak, clientSequence, body.Slice(0, 4 + 4 * n));
                        c.NaksSent++;
                    }
                    break;
            }
        }

        if (partial.Count > 0)
            Fail(c, $"{partial.Count} messages arrived in part");
    }
}
