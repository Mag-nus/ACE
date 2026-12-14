using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;

using ACE.Common;
using ACE.Server.Network;

// usage: wirerig <ACE build dir> <dump file> [random sessions] [steps a session] [seed] [full]
//        wirerig <ACE build dir> stress [seconds] [sessions] [seed]
//        wirerig <ACE build dir> alloc [updates]
//
// Drives the real NetworkSession of the build in <ACE build dir> through its public members, receives what it sends
// on loopback sockets, and checks every datagram as a client would: the layout, the size, the checksum against the
// client's own copy of the key stream, the packet sequence, that every message arrives whole and once, and that a
// retransmission is the first transmission with the flag set.
//
// Everything that would differ from run to run is pinned (the seeds, the server's clock, the send gates) or, for the
// one field that cannot be pinned, set to 0 in the dump (the holding time of an EchoResponse). So the dump of one
// build can be compared with the dump of another: `cmp a.dump b.dump`. The scripted scenarios are dumped in hex; the
// random sessions as one hash a datagram, or in hex too with `full`.
//
// The rig reaches into the session only for its gates, by name: nextSend, nextAck, nextResync,
// lastCachedPacketPruneTime, LastRequestForRetransmitTime, and Timers.PortalYearTicks.
//
// `stress` puts the threads of a running server on each session at once. See Stress.cs.
// `alloc` measures what one Update allocates, takes and keeps. See Alloc.cs.
if (args.Length < 2)
{
    Console.Error.WriteLine("usage: wirerig <ACE build dir> <dump file> [random sessions = 60] [steps a session = 400] [seed = 1] [full]");
    Console.Error.WriteLine("       wirerig <ACE build dir> stress [seconds = 15] [sessions = 4] [seed = 1]");
    Console.Error.WriteLine("       wirerig <ACE build dir> alloc [updates = 200000]");
    return 2;
}

var dir = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    var p = Path.Combine(dir, name.Name + ".dll");
    return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
};

if (args[1] == "alloc")
    return Rig.RunAlloc(dir, args.Length > 2 ? int.Parse(args[2]) : 200000);

if (args[1] == "stress")
    return Rig.RunStress(dir,
        args.Length > 2 ? int.Parse(args[2]) : 15,
        args.Length > 3 ? int.Parse(args[3]) : 4,
        args.Length > 4 ? ulong.Parse(args[4]) : 1);

return Rig.Run(dir, args[1],
    args.Length > 2 ? int.Parse(args[2]) : 60,
    args.Length > 3 ? int.Parse(args[3]) : 400,
    args.Length > 4 ? ulong.Parse(args[4]) : 1,
    args.Length > 5 && args[5] == "full");

static class Rig
{
    public const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public static ConnectionListener ListenerA;
    public static IPEndPoint Ep1, Ep2;

    static Socket sockA, sockB, recv1, recv2;
    static int portA, portB;
    static readonly byte[] marker = { 0x7E, 0x7E, 0x7E };
    static readonly byte[] receiveBuffer = new byte[65536];

    static FieldInfo nextSend, nextAck, nextResync, lastPrune, lastNakTime;
    static MethodInfo setTicks;

    static StreamWriter dump;
    static readonly SHA256 sha = SHA256.Create();

    /// <summary>Datagrams go into the dump as a hash, not in hex</summary>
    public static bool Compact;

    public static long Lines;
    public static int FailCount, Peers, Updates, Datagrams, Messages, Fragments, Retransmits, Refused, Rejects, ServerNaks, ConnectResends,
        Oversize, MaxDatagram, SeveralBundles, HeadersWithFragments, PacketsWithSeveralFragments, HeldUpdates, FlagWithoutFragments;
    public static long Bytes;
    public static readonly List<string> Fails = new();
    public static readonly SortedDictionary<uint, int> ByFlags = new();

    public static int RunAlloc(string dir, int iterations)
    {
        Init();
        return Alloc.Run(dir, iterations);
    }

    public static int RunStress(string dir, int seconds, int sessions, ulong seed)
    {
        Init();
        return Stress.Run(dir, seconds, sessions, seed);
    }

    public static int Run(string dir, string dumpPath, int sessions, int steps, ulong seed, bool full)
    {
        Init();

        using (dump = new StreamWriter(dumpPath, false, new UTF8Encoding(false)) { NewLine = "\n" })
        {
            Scenarios.Scripted();

            Compact = !full;
            Scenarios.Random(sessions, steps, seed);
        }

        Report(dir, dumpPath, sessions, steps, seed);
        return FailCount == 0 && SeveralBundles == 0 ? 0 : 1;
    }

    static void Init()
    {
        ConfigManager.Initialize(new MasterConfiguration());

        var session = typeof(NetworkSession);
        FieldInfo Field(string name) => session.GetField(name, Any) ?? throw new MissingFieldException($"NetworkSession.{name}: the rig sets it, so the build must keep it");
        nextSend = Field("nextSend");
        nextAck = Field("nextAck");
        nextResync = Field("nextResync");
        lastPrune = Field("lastCachedPacketPruneTime");
        lastNakTime = Field("LastRequestForRetransmitTime");
        setTicks = session.Assembly.GetType("ACE.Server.Entity.Timers", true).GetProperty("PortalYearTicks", Any).GetSetMethod(true)
            ?? throw new MissingMethodException("Timers.PortalYearTicks has no setter");

        Open(session.Assembly);
    }

    static void Report(string dir, string dumpPath, int sessions, int steps, ulong seed)
    {
        var server = Path.Combine(dir, "ACE.Server.dll");
        Console.WriteLine($"build      {server}  ({File.GetLastWriteTime(server):yyyy-MM-dd HH:mm:ss})");
        Console.WriteLine($"sessions   {Peers} ({sessions} random of {steps} steps, seed {seed}), {Updates} updates ({HeldUpdates} with sending held back)");
        Console.WriteLine($"datagrams  {Datagrams} ({Bytes} bytes), largest {MaxDatagram}, over {Wire.MaxDatagram} bytes: {Oversize}, with the fragments flag and no fragment: {FlagWithoutFragments}");
        Console.WriteLine($"messages   {Messages} in {Fragments} fragments; packets with several fragments {PacketsWithSeveralFragments}, with optional headers and fragments {HeadersWithFragments}");
        Console.WriteLine($"retransmit {Retransmits} sent, {Refused} refused in {Rejects} refusals; the server's own requests {ServerNaks}; connect requests repeated {ConnectResends}");
        Console.WriteLine("by flags   " + string.Join("  ", ByFlags.Select(kv => $"{kv.Key:X8}:{kv.Value}")));
        Console.WriteLine($"dump       {dumpPath}  {Lines} lines  sha256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dumpPath))).ToLowerInvariant()}");
        if (SeveralBundles > 0)
            Console.WriteLine($"TIMING     {SeveralBundles} updates sent more than one bundle (a pause of 5 ms or more inside Update): this dump will not compare, run again");
        Console.WriteLine($"kind 3     {(RigMessage.HasBuilt ? "messages built before their constructor" : "stream messages (the rig was not compiled with -p:Built=true)")}");
        Console.WriteLine(FailCount == 0 ? "RESULT     every datagram passed" : $"RESULT     {FailCount} FAILURES");
        foreach (var f in Fails)
            Console.WriteLine("  " + f);
        if (FailCount > Fails.Count)
            Console.WriteLine($"  ... and {FailCount - Fails.Count} more");

    }

    static void Open(Assembly server)
    {
        Socket Udp()
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return s;
        }

        sockA = Udp(); sockB = Udp(); recv1 = Udp(); recv2 = Udp();
        recv1.ReceiveBufferSize = recv2.ReceiveBufferSize = 4 << 20;
        portA = ((IPEndPoint)sockA.LocalEndPoint).Port;
        portB = ((IPEndPoint)sockB.LocalEndPoint).Port;
        Ep1 = (IPEndPoint)recv1.LocalEndPoint;
        Ep2 = (IPEndPoint)recv2.LocalEndPoint;

        // The two listeners of a server: the client sends to the first, and after the handshake the server sends from the second.
        // SocketManager pairs them by the same IPAddress object and a different port.
        var host = IPAddress.Loopback;
        ConnectionListener Listener(Socket socket, int port)
        {
            var listener = new ConnectionListener(host, (uint)port);
            typeof(ConnectionListener).GetProperty("Socket").SetValue(listener, socket);
            typeof(ConnectionListener).GetProperty("ListenerEndpoint").SetValue(listener, new IPEndPoint(host, port));
            return listener;
        }
        ListenerA = Listener(sockA, portA);
        var listenerB = Listener(sockB, portB);
        server.GetType("ACE.Server.Network.Managers.SocketManager", true).GetField("listeners", Any).SetValue(null, new[] { ListenerA, listenerB });
    }

    /// <summary>
    /// Everything the server has sent since the last call, in order. A marker datagram goes through each of the server's
    /// two sockets after the server's own, so nothing here waits on a timer.
    /// </summary>
    public static List<(int Socket, byte[] Data)> Drain()
    {
        var list = new List<(int, byte[])>();
        sockA.SendTo(marker, Ep1);
        sockB.SendTo(marker, Ep2);
        DrainOne(recv1, 1, portA, list);
        DrainOne(recv2, 2, portB, list);
        return list;
    }

    static void DrainOne(Socket socket, int index, int fromPort, List<(int, byte[])> list)
    {
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        while (true)
        {
            if (!socket.Poll(5_000_000, SelectMode.SelectRead))
                throw new TimeoutException("the marker datagram did not arrive");

            var length = socket.ReceiveFrom(receiveBuffer, ref from);
            var data = receiveBuffer.AsSpan(0, length).ToArray();

            if (((IPEndPoint)from).Port != fromPort)
                Fail($"a datagram for endpoint {index} came from port {((IPEndPoint)from).Port}, not from the server's socket {index}");
            else if (data.AsSpan().SequenceEqual(marker))
                return;

            list.Add((index, data));
        }
    }

    public static void Gates(NetworkSession net, bool send, bool ack, bool sync, bool prune, double ticks)
    {
        nextSend.SetValue(net, send ? DateTime.MinValue : DateTime.MaxValue);
        nextAck.SetValue(net, ack ? DateTime.MinValue : DateTime.MaxValue);
        nextResync.SetValue(net, sync ? DateTime.MinValue : DateTime.MaxValue);
        lastPrune.SetValue(net, prune ? DateTime.MinValue : DateTime.UtcNow.AddDays(1));
        setTicks.Invoke(null, new object[] { ticks });
    }

    public static void SetTicks(double ticks) => setTicks.Invoke(null, new object[] { ticks });

    /// <summary>For the thread that calls Update in the stress run: a bundle may always go, and now and then an ack and a time sync fall due</summary>
    public static void StressGates(NetworkSession net, bool ack, bool sync)
    {
        nextSend.SetValue(net, DateTime.MinValue);
        if (ack) nextAck.SetValue(net, DateTime.MinValue);
        if (sync) nextResync.SetValue(net, DateTime.MinValue);
    }

    /// <summary>Whether the session may ask the client for a retransmit when the next packet arrives ahead of its turn</summary>
    public static void AllowServerNak(NetworkSession net, bool allow) => lastNakTime.SetValue(net, allow ? DateTime.MinValue : DateTime.MaxValue);

    public static void Line(string text)
    {
        dump.Write(text);
        dump.Write('\n');
        Lines++;
    }

    public static void Datagram(int socket, Wire.Parsed p)
    {
        var bytes = Wire.Normalised(p);
        var shown = Compact ? Convert.ToHexString(sha.ComputeHash(bytes), 0, 12) : Convert.ToHexString(bytes);
        Line($"< {socket} {bytes.Length} {p.Text}{(p.Error == null ? "" : " ERROR " + p.Error)} | {shown}");
    }

    public static void Fail(string text)
    {
        FailCount++;
        var line = $"line {Lines}: {text}";
        if (Fails.Count < 40)
            Fails.Add(line);
        Line("! " + text);
    }
}
