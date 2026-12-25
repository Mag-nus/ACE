using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using ACE.Server.Network;

namespace NetE2E
{
    /// <summary>
    /// The private retransmission cache of a real NetworkSession, whichever class of packet the build under test keeps in it:
    /// ServerPacket up to #4602, the internal WirePacket since #4603. TryRemove allocates nothing: the modes call it while they measure.
    /// </summary>
    public abstract class PacketCache
    {
        static readonly FieldInfo Field = typeof(NetworkSession).GetField("cachedPackets", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new MissingFieldException("NetworkSession.cachedPackets");

        public static PacketCache Of(NetworkSession session)
        {
            var packetType = Field.FieldType.GetGenericArguments()[1];
            return (PacketCache)Activator.CreateInstance(typeof(PacketCache<>).MakeGenericType(packetType), Field.GetValue(session));
        }

        public abstract int Count { get; }
        public abstract ICollection<uint> Keys { get; }
        public abstract bool TryRemove(uint sequence);
        /// <summary>The cached packet object, null when there is none</summary>
        public abstract object Get(uint sequence);

        public PacketHeaderFlags Flags(uint sequence) => Get(sequence) is var p && p is ServerPacket s ? s.Header.Flags : (PacketHeaderFlags)Wire(p, "Flags").GetValue(p);

        /// <summary>The bytes of the cached packets' datagrams on average</summary>
        public double AverageDatagram() => Keys.Average(k => Get(k) is var p && p is ServerPacket s ? s.Header.Size + 20.0 : ((byte[])Wire(p, "Data").GetValue(p)).Length);

        /// <summary>Moves the send time of every cached packet back</summary>
        public void Age(ushort seconds)
        {
            foreach (var k in Keys)
            {
                var p = Get(k);
                if (p is ServerPacket s) s.Header.Time -= seconds;
                else { var time = Wire(p, "Time"); time.SetValue(p, (ushort)((ushort)time.GetValue(p) - seconds)); }
            }
        }

        static FieldInfo Wire(object packet, string name) => packet.GetType().GetField(name) ?? throw new MissingFieldException(packet.GetType().Name, name);
    }

    public sealed class PacketCache<T>(ConcurrentDictionary<uint, T> packets) : PacketCache where T : class
    {
        public override int Count => packets.Count;
        public override ICollection<uint> Keys => packets.Keys;
        public override bool TryRemove(uint sequence) => packets.TryRemove(sequence, out _);
        public override object Get(uint sequence) => packets.TryGetValue(sequence, out var packet) ? packet : null;
    }
}
