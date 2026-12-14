using System.Buffers.Binary;
using System.Diagnostics;

using ACE.Common.Cryptography;
using ACE.Server.Network;
using ACE.Server.Network.Enum;
using ACE.Server.Network.GameMessages;
using ACE.Server.Network.Packets;

/// <summary>A message of any size for any queue. Payload is what the client must put back together.</summary>
sealed class RigMessage : GameMessage
{
    public byte[] Payload { get; private set; }

    RigMessage(GameMessageGroup group) : base(GameMessageOpcode.None, group) { }
    RigMessage(GameMessageGroup group, int capacity) : base(GameMessageOpcode.None, group, capacity) { }
    RigMessage(GameMessageOpcode opcode, GameMessageGroup group) : base(opcode, group) { }
#if BUILT
    RigMessage(GameMessageGroup group, byte[] data) : base(GameMessageOpcode.None, group, data) { }
#endif

    /// <param name="kind">0: the default stream. 1: a stream made with a capacity. 2: with an opcode, which adds 4 bytes in front.
    /// 3: built before the constructor, where the rig was compiled for a build that has that constructor (-p:Built=true), and kind 0 elsewhere.
    /// A built message has no stream, and the rig does not read its Data, which would make one.</param>
    public static RigMessage Make(int group, byte[] body, int kind = 0, int capacity = 0)
    {
        var g = (GameMessageGroup)group;
#if BUILT
        if (kind == 3)
            return new RigMessage(g, (byte[])body.Clone()) { Payload = body };
#endif
        var m = kind switch
        {
            1 => new RigMessage(g, capacity),
            2 => new RigMessage((GameMessageOpcode)0xF7B0, g),
            _ => new RigMessage(g),
        };
        m.Writer.Write(body);
        m.Payload = m.Data.ToArray();
        return m;
    }

#if BUILT
    public const bool HasBuilt = true;
#else
    public const bool HasBuilt = false;
#endif
}

/// <summary>
/// One session of the server and the client's side of it: what was handed to the session, and so what must arrive.
/// </summary>
sealed class Peer
{
    public const int Groups = 12;

    public readonly string Name;
    public readonly Session Session;
    public readonly NetworkSession Net;
    public readonly Rng Rng;

    /// <summary>The server's clock, Timers.PortalYearTicks. Set before every Update.</summary>
    public double Ticks;

    readonly ISAAC keys;
    readonly ushort clientId, serverId;
    readonly byte[] serverSeed = new byte[4], clientSeed = new byte[4];

    uint packetSequence = uint.MaxValue;
    uint fragmentSequence;
    readonly List<byte[]>[] pending = new List<byte[]>[Groups];
    readonly int[] pendingBytes = new int[Groups];
    readonly Dictionary<uint, List<Wire.Parsed>> firstTransmissions = new();

    // The client's own packets: the last one the session took in order, and the ones it holds because they came early
    uint clientSequence = 1;
    readonly SortedSet<uint> held = new();

    bool ackDue, syncDue, echoDue;
    float echoTime;
    // Stopwatch timestamps around the last echo request and around the last Update: between them lies the holding time
    long echoBefore, echoAfter, updateBefore, updateAfter;
    bool secondEndpoint;
    byte[] connectRequest;
    int connectResends;
    readonly Queue<uint[]> refusalsDue = new();

    public Peer(string name, ulong seed, double ticks)
    {
        Name = name;
        Rng = new Rng(seed);
        Ticks = ticks;
        clientId = (ushort)Rng.Between(1, 60000);
        serverId = (ushort)Rng.Between(1, 60000);
        Rng.Fill(serverSeed);
        Rng.Fill(clientSeed);

        Session = new Session(Rig.ListenerA, Rig.Ep1, clientId, serverId);
        Net = Session.Network;

        // The session draws its seeds from Random. Pin them, as the first thing, so that a run can be repeated.
        Net.ConnectionData.IssacServer = new ISAAC((byte[])serverSeed.Clone());
        Net.ConnectionData.CryptoClient = new CryptoSystem((byte[])clientSeed.Clone());
        keys = new ISAAC((byte[])serverSeed.Clone());

        fragmentSequence = Net.ConnectionData.FragmentSequence;
        for (var i = 0; i < Groups; i++)
            pending[i] = new List<byte[]>();

        Rig.Peers++;
    }

    public uint LastSequence => packetSequence;
    public int PendingBytes(int group) => pendingBytes[group];
    public bool HoldsEarlyPackets => held.Count > 0;

    void Fail(string text) => Rig.Fail($"[{Name}] {text}");

    // ---------------------------------------------------------------- what the server does

    /// <summary>The ConnectRequest, as AuthenticationHandler sends it, and then the state NetworkManager sets on the ConnectResponse.</summary>
    public void ConnectRequest()
    {
        Rig.Line("> connect request");
        Net.EnqueueSend(new PacketOutboundConnectRequest(Ticks, Rng.Next(), clientId, (byte[])serverSeed.Clone(), (byte[])clientSeed.Clone()));
    }

    public void Handshake(int resends = 0)
    {
        ConnectRequest();
        Session.State = SessionState.AuthConnectResponse;
        Expect(Update(), 1, "the connect request");

        for (var i = 0; i < resends; i++)
        {
            Rig.Line("> connect request again");
            Net.ResendConnectRequest();
            connectResends++;
            Expect(Update(), 1, "the repeated connect request");
        }

        Rig.Line("> connect response: the server sends from its second socket from here on");
        Session.SetS2CEndpoint(Rig.Ep2);
        Net.sendResync = true;
        Session.State = SessionState.AuthConnected;
        secondEndpoint = true;
    }

    public RigMessage Message(int group, int size, int kind = 0)
    {
        if (kind == 2 && size < 5) kind = 0;
        var body = new byte[kind == 2 ? size - 4 : size];
        Rng.Fill(body);
        // A capacity under and over the size: the stream grows, or its buffer is longer than the message
        return RigMessage.Make(group, body, kind, kind == 1 ? (Rng.Chance(50) ? size / 2 : size + Rng.Between(0, 300)) : 0);
    }

    public void Msg(int group, int size, int kind = 0) => Enqueue(new[] { Message(group, size, kind) });

    public void Enqueue(IReadOnlyList<RigMessage> messages, bool asEnumerable = false)
    {
        foreach (var m in messages)
        {
            pending[(int)m.Group].Add(m.Payload);
            pendingBytes[(int)m.Group] += m.Payload.Length;
        }
        Rig.Line($"> enqueue{(asEnumerable ? " (enumerable)" : "")} {string.Join(' ', messages.Select(m => $"q{(int)m.Group}:{m.Payload.Length}"))}");

        if (asEnumerable)
            Net.EnqueueSend(new List<GameMessage>(messages));
        else
            Net.EnqueueSend(messages.ToArray<GameMessage>());
    }

    public void Referral()
    {
        Rig.Line("> referral");
        Net.EnqueueSend(new PacketOutboundReferral(Rng.Next(), new[] { "127", "0", "0", "1" }, new byte[] { 127, 0, 0, 1 }, 9000, false, new byte[] { 10, 0, 0, 1 }));
    }

    public void ServerSwitch()
    {
        Rig.Line("> server switch");
        Net.EnqueueSend(new PacketOutboundServerSwitch());
    }

    public void Refuse(params uint[] sequences)
    {
        Rig.Line($"> refusal [{string.Join(',', sequences)}]");
        refusalsDue.Enqueue(sequences);
        Net.EnqueueSend(new PacketRejectRetransmit(sequences.ToList()));
    }

    /// <summary>
    /// One Update with every gate set: whether a bundle may go out, whether an ack and a time sync fall due, and
    /// whether the cache of sent packets is pruned by age.
    /// </summary>
    /// <returns>The number of datagrams it sent</returns>
    public int Update(bool send = true, bool ack = false, bool sync = false, bool prune = false)
    {
        Rig.Gates(Net, send, ack, sync, prune, Ticks);
        if (ack) ackDue = true;
        if (sync && Net.sendResync) syncDue = true;

        Rig.Line($"> update{(send ? "" : " held")}{(ack ? " ack" : "")}{(sync ? " sync" : "")}{(prune ? " prune" : "")} ticks={Ticks:R}");
        Rig.Updates++;
        if (!send) Rig.HeldUpdates++;

        updateBefore = Stopwatch.GetTimestamp();
        Net.Update();
        updateAfter = Stopwatch.GetTimestamp();

        var got = Rig.Drain();
        CheckUpdate(got, send);
        return got.Count;
    }

    /// <summary>
    /// A message of no bytes: the update that takes its bundle throws, and the bundle is lost with every message in it.
    /// Nothing may arrive, and the session must work on. The messages still took their fragment sequences.
    /// </summary>
    public void Empty(int group, params int[] sizesBefore)
    {
        var lost = new List<GameMessage>();
        foreach (var size in sizesBefore)
            lost.Add(Message(group, size));
        lost.Add(RigMessage.Make(group, Array.Empty<byte>()));
        Rig.Line($"> enqueue, to be lost: {string.Join(' ', sizesBefore.Select(s => $"q{group}:{s}"))} q{group}:0");
        Net.EnqueueSend(lost.ToArray());

        Rig.Gates(Net, true, false, false, false, Ticks);
        var thrown = "nothing";
        try { Net.Update(); }
        catch (Exception e) { thrown = $"{e.GetType().Name}: {e.Message}"; }
        Rig.Line($"> update threw {thrown}");
        Rig.Updates++;
        if (thrown == "nothing") Fail("the update of a bundle with a message of no bytes did not throw");

        var got = Rig.Drain();
        if (got.Count != 0) Fail($"the update that threw sent {got.Count} datagrams");
        fragmentSequence += (uint)lost.Count;
        if (fragmentSequence != Net.ConnectionData.FragmentSequence)
            Fail($"after the update that threw the next fragment sequence is {Net.ConnectionData.FragmentSequence}, expected {fragmentSequence}");
    }

    /// <summary>Lets real time pass: the only use is the holding time of an echo</summary>
    public void Pause(int milliseconds) => Thread.Sleep(milliseconds);

    public void Expect(int actual, int expected, string what)
    {
        if (actual != expected)
            Fail($"{what}: {actual} datagrams, expected {expected}");
    }

    /// <summary>Sends what is left, then checks that nothing is owed and nothing more comes.</summary>
    public void Finish()
    {
        CatchUp();

        for (var i = 0; i <= Groups && (ackDue || syncDue || echoDue || pending.Any(p => p.Count > 0)); i++)
            Update();

        if (pending.Any(p => p.Count > 0)) Fail("messages were never sent");
        Expect(Update(), 0, "an update with nothing to send");
        if (refusalsDue.Count > 0) Fail($"{refusalsDue.Count} refusals were never sent");
        if (connectResends > 0) Fail("a repeated connect request was never sent");
    }

    // ---------------------------------------------------------------- what the client sends

    void Inbound(uint flags, uint sequence, ReadOnlySpan<byte> body)
    {
        var b = new byte[Wire.HeaderSize + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 0xBADD70DD);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), clientId);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16), (ushort)body.Length);
        body.CopyTo(b.AsSpan(Wire.HeaderSize));
        // A plain checksum: the session takes one on any packet
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), Wire.Hash32(b.AsSpan(0, Wire.HeaderSize)) + Wire.Hash32(body));

        var packet = new ClientPacket();
        if (!packet.Unpack(b, b.Length))
            throw new InvalidOperationException("the rig made a client packet that does not unpack");

        Net.ProcessPacket(packet);
    }

    /// <summary>A packet in its turn moves the session's last received sequence on, past any it held.</summary>
    void Arrived(uint sequence)
    {
        if (sequence == clientSequence + 1)
        {
            clientSequence = sequence;
            while (held.Remove(clientSequence + 1))
                clientSequence++;
        }
        else if (sequence > clientSequence + 1)
            held.Add(sequence);
    }

    void NothingSentHere(string what)
    {
        foreach (var (socket, data) in Rig.Drain())
        {
            CheckDatagram(socket, data, null, false);
            Fail($"a datagram went out on {what}, outside Update");
        }
    }

    /// <summary>The next packet of the client, with nothing in it</summary>
    public void Plain()
    {
        var sequence = clientSequence + 1;
        Rig.Line($"> client packet {sequence}");
        Inbound(0, sequence, default);
        Arrived(sequence);
        NothingSentHere("a client packet");
    }

    public void Echo(float clientTime)
    {
        var sequence = clientSequence + 1;
        Rig.Line($"> client echo request {clientTime:R} in packet {sequence}");
        Span<byte> body = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(body, clientTime);
        echoBefore = Stopwatch.GetTimestamp();
        Inbound(Wire.EchoRequest, sequence, body);
        echoAfter = Stopwatch.GetTimestamp();
        Arrived(sequence);
        echoDue = true;
        echoTime = clientTime;
        NothingSentHere("an echo request");
    }

    /// <summary>The client says it has every packet below this sequence</summary>
    public void Ack(uint sequence)
    {
        Rig.Line($"> client ack {sequence}");
        Span<byte> body = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(body, sequence);
        Inbound(Wire.Ack, clientSequence, body);
        NothingSentHere("an ack");
    }

    /// <summary>
    /// A packet ahead of its turn. The session holds it and, when allowed, asks the client for the ones before it.
    /// </summary>
    public void Early(int ahead, bool serverAsks = true)
    {
        var sequence = clientSequence + (uint)ahead;
        Rig.Line($"> client packet {sequence}, {ahead - 1} ahead of its turn{(serverAsks ? "" : " (the session may not ask yet)")}");
        Rig.AllowServerNak(Net, serverAsks);
        Inbound(0, sequence, default);
        Arrived(sequence);
        NothingSentHere("an early packet");
    }

    /// <summary>The client sends what the session is waiting for</summary>
    public void CatchUp()
    {
        while (held.Count > 0)
            Plain();
    }

    /// <summary>The client asks for these packets again</summary>
    /// <param name="expectRetransmitted">How many must come back, or -1 to leave that to the comparison of the dumps</param>
    public void Nak(int expectRetransmitted, params uint[] sequences)
    {
        Rig.Line($"> client nak [{string.Join(',', sequences)}]");
        var body = new byte[4 + 4 * sequences.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)sequences.Length);
        for (var i = 0; i < sequences.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4 + 4 * i), sequences[i]);
        Inbound(Wire.Nak, clientSequence, body);

        // The retransmissions go out at once, and in the order asked. What is not sent again is refused at the next Update.
        var again = new List<Wire.Parsed>();
        foreach (var (socket, data) in Rig.Drain())
            CheckDatagram(socket, data, again, false);

        var next = 0;
        var refused = new List<uint>();
        foreach (var s in sequences)
        {
            if (next < again.Count && again[next].Sequence == s) next++;
            else refused.Add(s);
        }
        if (next != again.Count)
            Fail("the retransmissions are not the sequences asked for, in order");
        if (expectRetransmitted >= 0 && again.Count != expectRetransmitted)
            Fail($"{again.Count} retransmissions, expected {expectRetransmitted}");
        if (refused.Count > 0)
            refusalsDue.Enqueue(refused.ToArray());
        Rig.Refused += refused.Count;
    }

    // ---------------------------------------------------------------- the checks

    /// <summary>The checks of one datagram that need no knowledge of the Update it came from</summary>
    /// <param name="retransmissions">Where a retransmission goes, or null when none was asked for</param>
    Wire.Parsed CheckDatagram(int socket, byte[] data, List<Wire.Parsed> retransmissions, bool inUpdate)
    {
        var p = Wire.Parse(data);
        Rig.Datagram(socket, p);
        Rig.Datagrams++;
        Rig.Bytes += data.Length;
        if (data.Length > Rig.MaxDatagram) Rig.MaxDatagram = data.Length;

        if (p.Error != null)
        {
            Fail($"packet {p.Sequence}: {p.Error}");
            return null;
        }

        Rig.ByFlags[p.Flags] = Rig.ByFlags.GetValueOrDefault(p.Flags) + 1;
        if (data.Length > Wire.MaxDatagram) Rig.Oversize++;
        if (p.Frags.Count > 1) Rig.PacketsWithSeveralFragments++;
        if (p.FlagWithoutFragments) Rig.FlagWithoutFragments++;
        if (p.Frags.Count > 0 && (p.Flags & (Wire.Ack | Wire.TimeSync | Wire.EchoResponse)) != 0) Rig.HeadersWithFragments++;

        if (socket != (secondEndpoint ? 2 : 1))
            Fail($"packet {p.Sequence} arrived at endpoint {socket}");
        if (p.Id != serverId) Fail($"packet {p.Sequence}: id {p.Id}, the server's is {serverId}");
        if (p.Iteration != 1) Fail($"packet {p.Sequence}: iteration {p.Iteration}");

        if (p.Has(Wire.Retransmission))
        {
            Rig.Retransmits++;
            if (retransmissions == null)
                Fail($"packet {p.Sequence}: a retransmission nobody asked for");
            else
                retransmissions.Add(p);

            var known = firstTransmissions.TryGetValue(p.Sequence, out var firsts) && firsts.Any(first => Wire.AsRetransmission(first).AsSpan().SequenceEqual(data));
            if (!known)
                Fail($"packet {p.Sequence}: the retransmission is not a packet first sent with that sequence, flagged and summed again with its key");
            return p;
        }

        if (!inUpdate)
            Fail($"packet {p.Sequence}: a first transmission outside Update");

        if (connectResends > 0 && connectRequest != null && data.AsSpan().SequenceEqual(connectRequest))
        {
            connectResends--;
            Rig.ConnectResends++;
            return p;
        }

        if (p.Time != (ushort)Ticks)
            Fail($"packet {p.Sequence}: time {p.Time}, the clock says {(ushort)Ticks}");

        // The checksum, as the client checks it: it takes the next key for every packet with an encrypted checksum
        if (p.Has(Wire.Encrypted))
        {
            var key = keys.Next();
            if (p.Checksum != p.HeaderHash + (p.PayloadHash ^ key))
                Fail($"packet {p.Sequence}: the checksum is not the one the client's next key gives");
        }
        else if (p.Checksum != p.HeaderHash + p.PayloadHash)
            Fail($"packet {p.Sequence}: the plain checksum is wrong");

        // The sequence: an ack on its own, a request for retransmission and a refusal reuse the last one
        uint expected;
        if (p.Flags == Wire.Ack || p.Has(Wire.Nak) || p.Has(Wire.Reject))
            expected = packetSequence;
        else
        {
            // The first packet with an encrypted checksum is 2: the client starts its count there
            if (p.Has(Wire.Encrypted) && packetSequence == 0)
                packetSequence = 1;
            expected = unchecked(++packetSequence);
        }
        if (p.Sequence != expected)
            Fail($"packet sequence {p.Sequence}, expected {expected}");

        if (p.Has(Wire.ConnectRequest))
            connectRequest = data;

        if (p.Has(Wire.Nak))
            Rig.ServerNaks++;

        if (p.Has(Wire.Reject))
        {
            Rig.Rejects++;
            if (refusalsDue.Count == 0)
                Fail($"a refusal [{string.Join(',', p.List)}] that is not owed");
            else
            {
                var due = refusalsDue.Dequeue();
                if (!due.AsSpan().SequenceEqual(p.List))
                    Fail($"a refusal of [{string.Join(',', p.List)}], owed is [{string.Join(',', due)}]");
            }
        }

        if (!firstTransmissions.TryGetValue(p.Sequence, out var list))
            firstTransmissions[p.Sequence] = list = new List<Wire.Parsed>();
        list.Add(p);

        return p;
    }

    /// <summary>
    /// What one Update sent, against what was due: at most one bundle, the one of the lowest queue with anything to
    /// send, with every message of that queue whole and once, and the optional headers of queue 0.
    /// </summary>
    void CheckUpdate(List<(int Socket, byte[] Data)> got, bool send)
    {
        var fragments = new List<(Wire.Parsed Packet, Wire.Frag Frag)>();
        uint headers = 0;
        var bundlePackets = 0;

        foreach (var (socket, data) in got)
        {
            var p = CheckDatagram(socket, data, null, true);
            if (p == null || p.Has(Wire.Retransmission) || p.Has(Wire.Direct))
                continue;

            bundlePackets++;
            var h = p.Flags & (Wire.Ack | Wire.TimeSync | Wire.EchoResponse);
            if ((headers & h) != 0)
                Fail($"packet {p.Sequence}: an optional header a second time in one update");
            headers |= h;

            if (p.Has(Wire.Ack) && p.AckValue != clientSequence)
                Fail($"packet {p.Sequence}: acks {p.AckValue}, the last client packet in order is {clientSequence}");
            if (p.Has(Wire.TimeSync) && p.SyncValue != Ticks)
                Fail($"packet {p.Sequence}: time sync {p.SyncValue:R}, the clock says {Ticks:R}");
            if (p.Has(Wire.EchoResponse))
            {
                if (p.EchoTime != echoTime)
                    Fail($"packet {p.Sequence}: echoes {p.EchoTime:R}, the request said {echoTime:R}");

                // The holding time is the one field the dump cannot compare, so it is checked here against the rig's own clock
                var least = (float)Stopwatch.GetElapsedTime(echoAfter, updateBefore).TotalSeconds;
                var most = (float)Stopwatch.GetElapsedTime(echoBefore, updateAfter).TotalSeconds;
                if (!(p.HoldingTime >= least * 0.9999f - 1e-6f && p.HoldingTime <= most * 1.0001f + 1e-6f))
                    Fail($"packet {p.Sequence}: holding time {p.HoldingTime:R} s, the request was held between {least:R} and {most:R} s");
            }

            foreach (var f in p.Frags)
                fragments.Add((p, f));
        }

        var due = -1;
        if (send)
        {
            if (ackDue || syncDue || echoDue || pending[0].Count > 0)
                due = 0;
            else
                due = Array.FindIndex(pending, list => list.Count > 0);
        }

        if (due < 0)
        {
            if (bundlePackets > 0)
                Fail("a bundle went out with none due");
            return;
        }
        if (bundlePackets == 0)
        {
            Fail($"no bundle went out, queue {due} was due");
            return;
        }

        // Queue 0 is the only one with optional headers. Its bundle can be headers alone.
        var queues = fragments.Select(f => (int)f.Frag.Queue).Distinct().ToList();
        if (due == 0 && !queues.Contains(0))
            queues.Insert(0, 0);

        if (queues.Count > 1 && queues[0] == due && queues.SequenceEqual(queues.OrderBy(q => q)) && queues.All(q => q < Groups))
        {
            // The session sends one bundle an Update because the next may go 5 ms after the last. A pause that long inside
            // Update lets a second one out. That is the machine and not the build, but the dump no longer compares.
            Rig.SeveralBundles++;
            Rig.Line($"! TIMING: bundles of queues {string.Join(',', queues)} in one update");
        }
        else if (queues.Count != 1 || queues[0] != due)
        {
            Fail($"fragments of queues [{string.Join(',', queues)}], queue {due} was due");
            return;
        }

        var headersDue = (ackDue ? Wire.Ack : 0) | (syncDue ? Wire.TimeSync : 0) | (echoDue ? Wire.EchoResponse : 0);
        if (due != 0) headersDue = 0;
        if (headers != headersDue)
            Fail($"optional headers {headers:X8}, due {headersDue:X8}");
        if (due == 0)
            ackDue = syncDue = echoDue = false;

        foreach (var queue in queues)
            CheckMessages(queue, fragments.Where(f => f.Frag.Queue == queue));
    }

    void CheckMessages(int queue, IEnumerable<(Wire.Parsed Packet, Wire.Frag Frag)> fragments)
    {
        var messages = pending[queue];
        var seen = new bool[messages.Count][];

        foreach (var (packet, f) in fragments)
        {
            Rig.Fragments++;
            var number = f.Sequence - fragmentSequence;
            if (number >= (uint)messages.Count)
            {
                Fail($"packet {packet.Sequence}: fragment sequence {f.Sequence}, due are the {messages.Count} from {fragmentSequence}");
                continue;
            }

            var payload = messages[(int)number];
            var count = (payload.Length + Wire.FragmentData - 1) / Wire.FragmentData;
            if (f.Count != count || f.Index >= count)
            {
                Fail($"packet {packet.Sequence}: fragment {f.Index} of {f.Count}, the message of {payload.Length} bytes has {count}");
                continue;
            }

            seen[number] ??= new bool[count];
            if (seen[number][f.Index])
                Fail($"packet {packet.Sequence}: fragment {f.Index} of message {f.Sequence} a second time");
            seen[number][f.Index] = true;

            var start = f.Index * Wire.FragmentData;
            var length = Math.Min(Wire.FragmentData, payload.Length - start);
            if (f.Length != length || !packet.Bytes.AsSpan(f.Offset, f.Length).SequenceEqual(payload.AsSpan(start, length)))
                Fail($"packet {packet.Sequence}: fragment {f.Index} of message {f.Sequence} does not carry bytes {start} to {start + length} of the message");
        }

        for (var i = 0; i < messages.Count; i++)
            if (seen[i] == null || seen[i].Contains(false))
                Fail($"message {fragmentSequence + (uint)i} of queue {queue} ({messages[i].Length} bytes) did not arrive whole");

        fragmentSequence += (uint)messages.Count;
        Rig.Messages += messages.Count;
        messages.Clear();
        pendingBytes[queue] = 0;
    }
}
