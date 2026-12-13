using System.Buffers.Binary;
using System.Text;

/// <summary>
/// Reads a server datagram and checks it as a client would. None of this is ACE's code, so that a change to ACE's send
/// path cannot change the check with it.
/// </summary>
static class Wire
{
    public const uint Retransmission = 0x1, Encrypted = 0x2, Blob = 0x4, ServerSwitch = 0x100, Referral = 0x800, Nak = 0x1000, Reject = 0x2000,
        Ack = 0x4000, ConnectRequest = 0x40000, TimeSync = 0x1000000, EchoRequest = 0x2000000, EchoResponse = 0x4000000;

    /// <summary>The packets that do not come from a bundle of messages</summary>
    public const uint Direct = ServerSwitch | Referral | Nak | Reject | ConnectRequest;

    const uint Known = Retransmission | Encrypted | Blob | Direct | Ack | TimeSync | EchoResponse;

    public const int HeaderSize = 20, FragmentHeaderSize = 16, FragmentData = 448;

    /// <summary>The largest datagram of a packet that keeps to ServerPacket.MaxPacketSize</summary>
    public const int MaxDatagram = HeaderSize + 464;

    public static uint Hash32(ReadOnlySpan<byte> data)
    {
        var sum = (uint)data.Length << 16;
        var i = 0;
        for (; i + 4 <= data.Length; i += 4)
            sum += BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i));
        for (var shift = 24; i < data.Length; i++, shift -= 8)
            sum += (uint)data[i] << shift;
        return sum;
    }

    public readonly record struct Frag(uint Sequence, ushort Count, ushort Index, ushort Queue, int Offset, int Length);

    public sealed class Parsed
    {
        public byte[] Bytes;
        public uint Sequence, Flags, Checksum;
        public ushort Id, Time, Size, Iteration;
        public uint AckValue;
        public double SyncValue;
        public float EchoTime, HoldingTime;
        /// <summary>Where the EchoResponse's holding time is, or -1</summary>
        public int HoldingTimeOffset = -1;
        /// <summary>The sequences of a request for retransmission or of its refusal</summary>
        public uint[] List;
        public readonly List<Frag> Frags = new();
        public string Error;
        /// <summary>The fragments flag on a packet that carries none</summary>
        public bool FlagWithoutFragments;
        public uint HeaderHash, PayloadHash;
        public string Text;

        /// <summary>The key the checksum was made with. 0 for a checksum that is not encrypted.</summary>
        public uint Key => (Checksum - HeaderHash) ^ PayloadHash;

        public bool Has(uint flag) => (Flags & flag) != 0;
    }

    static uint HeaderHash(ReadOnlySpan<byte> datagram)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        datagram.Slice(0, HeaderSize).CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(8), 0xBADD70DD);
        return Hash32(header);
    }

    public static Parsed Parse(byte[] bytes)
    {
        var p = new Parsed { Bytes = bytes };
        var text = new StringBuilder();
        ParseInto(p, bytes, text);
        p.Text = text.ToString();
        return p;
    }

    static void ParseInto(Parsed p, ReadOnlySpan<byte> d, StringBuilder text)
    {
        if (d.Length < HeaderSize) { p.Error = "shorter than a header"; return; }

        p.Sequence = BinaryPrimitives.ReadUInt32LittleEndian(d);
        p.Flags = BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(4));
        p.Checksum = BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(8));
        p.Id = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(12));
        p.Time = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(14));
        p.Size = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(16));
        p.Iteration = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(18));
        p.HeaderHash = HeaderHash(d);

        text.Append($"seq={p.Sequence} flags={p.Flags:X8} id={p.Id} time={p.Time} size={p.Size} iter={p.Iteration}");

        if (p.Size != d.Length - HeaderSize) { p.Error = $"header size {p.Size}, datagram has {d.Length - HeaderSize}"; return; }
        if ((p.Flags & ~Known) != 0) { p.Error = $"flags the rig does not know: {p.Flags & ~Known:X8}"; return; }

        var body = d.Slice(HeaderSize);
        var at = 0;
        const string Past = "an optional header runs past the end";

        // In the order of the flag bits, which is the order the client reads them in
        if (p.Has(ServerSwitch)) { if (body.Length - at < 8) { p.Error = Past; return; } at += 8; }
        if (p.Has(Referral)) { if (body.Length - at < 32) { p.Error = Past; return; } at += 32; }
        foreach (var list in new[] { Nak, Reject })
            if (p.Has(list))
            {
                if (body.Length - at < 4) { p.Error = Past; return; }
                var count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(at));
                at += 4;
                if (count > 1000 || body.Length - at < (int)count * 4) { p.Error = Past; return; }
                if (p.List != null) { p.Error = "a request for retransmission and a refusal in one packet"; return; }
                p.List = new uint[count];
                for (var i = 0; i < count; i++, at += 4)
                    p.List[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(at));
                text.Append(list == Nak ? " nak[" : " reject[").AppendJoin(',', p.List).Append(']');
            }
        if (p.Has(Ack))
        {
            if (body.Length - at < 4) { p.Error = Past; return; }
            p.AckValue = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(at));
            text.Append($" ack={p.AckValue}");
            at += 4;
        }
        if (p.Has(ConnectRequest)) { if (body.Length - at < 32) { p.Error = Past; return; } at += 32; }
        if (p.Has(TimeSync))
        {
            if (body.Length - at < 8) { p.Error = Past; return; }
            p.SyncValue = BinaryPrimitives.ReadDoubleLittleEndian(body.Slice(at));
            text.Append($" sync={p.SyncValue:R}");
            at += 8;
        }
        if (p.Has(EchoResponse))
        {
            if (body.Length - at < 8) { p.Error = Past; return; }
            p.EchoTime = BinaryPrimitives.ReadSingleLittleEndian(body.Slice(at));
            p.HoldingTime = BinaryPrimitives.ReadSingleLittleEndian(body.Slice(at + 4));
            p.HoldingTimeOffset = HeaderSize + at + 4;
            text.Append($" echo={p.EchoTime:R}");
            at += 8;
        }

        // ServerPacket.CreateReadyToSendPacket hashes the optional headers as one block, and only when there are any
        if (at > 0)
            p.PayloadHash += Hash32(body.Slice(0, at));

        if (!p.Has(Blob))
        {
            if (at != body.Length) p.Error = $"{body.Length - at} bytes after the optional headers and no fragments flag";
            return;
        }

        text.Append(" frags=");
        // The session sets the flag when its bundle has messages, before it knows that one fits beside the optional headers
        if (at == body.Length) p.FlagWithoutFragments = true;
        while (at < body.Length)
        {
            if (body.Length - at < FragmentHeaderSize) { p.Error = "a fragment header runs past the end"; return; }
            var f = body.Slice(at);
            var sequence = BinaryPrimitives.ReadUInt32LittleEndian(f);
            var id = BinaryPrimitives.ReadUInt32LittleEndian(f.Slice(4));
            var count = BinaryPrimitives.ReadUInt16LittleEndian(f.Slice(8));
            var size = BinaryPrimitives.ReadUInt16LittleEndian(f.Slice(10));
            var index = BinaryPrimitives.ReadUInt16LittleEndian(f.Slice(12));
            var queue = BinaryPrimitives.ReadUInt16LittleEndian(f.Slice(14));
            if (size < FragmentHeaderSize || size > body.Length - at) { p.Error = $"fragment size {size} with {body.Length - at} bytes left"; return; }
            if (size > FragmentHeaderSize + FragmentData) { p.Error = $"fragment size {size}"; return; }
            if (id != 0x80000000) { p.Error = $"fragment id {id:X8}"; return; }
            if (index >= count) { p.Error = $"fragment index {index} of {count}"; return; }
            text.Append(p.Frags.Count == 0 ? "" : ",").Append($"{sequence}:{index}/{count}:q{queue}:{size - FragmentHeaderSize}");
            p.PayloadHash += Hash32(f.Slice(0, FragmentHeaderSize)) + Hash32(f.Slice(FragmentHeaderSize, size - FragmentHeaderSize));
            p.Frags.Add(new Frag(sequence, count, index, queue, HeaderSize + at + FragmentHeaderSize, size - FragmentHeaderSize));
            at += size;
        }
    }

    /// <summary>
    /// What a retransmission of this packet must be: the same bytes with the Retransmission flag, and the checksum made
    /// again with the key of the first transmission.
    /// </summary>
    public static byte[] AsRetransmission(Parsed original)
    {
        var r = (byte[])original.Bytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(4), original.Flags | Retransmission);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(8), HeaderHash(r) + (original.PayloadHash ^ original.Key));
        return r;
    }

    /// <summary>
    /// The datagram with the one field that depends on the clock set to 0: the holding time of an EchoResponse. The
    /// checksum becomes what the same key gives for those bytes.
    /// </summary>
    public static byte[] Normalised(Parsed p)
    {
        if (p.HoldingTimeOffset < 0 || p.Error != null)
            return p.Bytes;

        if ((p.HoldingTimeOffset - HeaderSize) % 4 != 0)
            throw new InvalidOperationException("the holding time is not on a word of the hash");

        var n = (byte[])p.Bytes.Clone();
        var word = BinaryPrimitives.ReadUInt32LittleEndian(n.AsSpan(p.HoldingTimeOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(n.AsSpan(p.HoldingTimeOffset), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(n.AsSpan(8), p.HeaderHash + ((p.PayloadHash - word) ^ p.Key));
        return n;
    }
}

/// <summary>xorshift64*: the same numbers on every runtime</summary>
sealed class Rng
{
    ulong s;
    ulong last;

    public Rng(ulong seed)
    {
        s = seed * 0x9E3779B97F4A7C15UL + 0x1234567887654321UL;
        if (s == 0) s = 1;
        for (var i = 0; i < 8; i++) Next();
    }

    public ulong Next() { s ^= s >> 12; s ^= s << 25; s ^= s >> 27; return s * 0x2545F4914F6CDD1DUL; }

    /// <summary>0 .. n-1</summary>
    public int Below(int n) => (int)(Next() % (ulong)n);

    public int Between(int low, int high) => low + Below(high - low + 1);

    public bool Chance(int percent) => Below(100) < percent;

    public void Fill(Span<byte> bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            if ((i & 7) == 0) last = Next();
            bytes[i] = (byte)(last >> ((i & 7) * 8));
        }
    }
}
