using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Network.GameMessages;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.Sequence;
using ACE.Server.Network.Structure;
using ACE.Server.Physics;
using ACE.Server.WorldObjects;

// usage: msgrig <ACE build dir> <dat dir> dump <file> [cases = 400000] [seed = 1]
//        msgrig <ACE build dir> <dat dir> alloc [messages = 2000000]
//        msgrig <ACE build dir> <dat dir> race [messages = 400000]
// (working directory: a folder with the server's Config.js)
//
// The four messages a busy server builds most: the position update, the motion update, the sound and the script.
// dump : each message for a random state, with the object's sequences before set and after read. Two builds write the same messages
//        when their dump files are the same. On a build whose GameMessage has DataLength and DataBuffer (what the send path reads),
//        the bytes are read through them first and then through Data, and the two must agree.
// alloc: what one message allocates and takes, on one thread.
// race : four threads read Data of the same new message at once. All must get the same stream with the message in it.
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
if (args.Length < 3) { Console.WriteLine("usage: msgrig <ACE build dir> <dat dir> dump <file> [cases] [seed] | alloc [messages] | race [messages]"); return 2; }
var dir = args[0];
AssemblyLoadContext.Default.Resolving += (ctx, name) => { var p = Path.Combine(dir, name.Name + ".dll"); return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null; };
return Rig.Run(args);

static class Rig
{
    static readonly SequenceType[] Types = { SequenceType.ObjectPosition, SequenceType.ObjectMovement, SequenceType.ObjectState, SequenceType.ObjectVector,
        SequenceType.ObjectTeleport, SequenceType.ObjectServerControl, SequenceType.ObjectForcePosition, SequenceType.ObjectVisualDesc, SequenceType.ObjectInstance };
    static readonly ushort[] Edge = { 0, 1, 2, 0x7FFE, 0x7FFF, 0x8000, 0xFFFE, 0xFFFF };
    static readonly MotionStance[] Stances = { MotionStance.Invalid, (MotionStance)0, MotionStance.NonCombat, MotionStance.HandCombat, MotionStance.SwordCombat, MotionStance.Magic };
    static readonly MotionCommand[] Commands = { MotionCommand.Invalid, MotionCommand.Ready, MotionCommand.WalkForward, MotionCommand.RunForward, MotionCommand.WalkBackwards,
        MotionCommand.TurnRight, MotionCommand.TurnLeft, MotionCommand.SideStepRight, MotionCommand.SideStepLeft, MotionCommand.Dead, MotionCommand.Twitch1, MotionCommand.AttackHigh1 };

    static PropertyInfo dataLength, dataBuffer;
    static WorldObject wo, target;
    static PhysicsObj physicsObj;
    static MethodInfo setPhysicsObj;
    static Random rnd;

    public static int Run(string[] args)
    {
        ACE.Common.ConfigManager.Initialize("Config.js");
        ACE.DatLoader.DatManager.Initialize(args[1], true, true);

        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        dataLength = typeof(GameMessage).GetProperty("DataLength", hidden);
        dataBuffer = typeof(GameMessage).GetProperty("DataBuffer", hidden);
        Console.WriteLine($"build      {args[0]}");
        Console.WriteLine($"send path  reads {(dataLength != null && dataBuffer != null ? "DataLength and DataBuffer" : "Data")}");

        wo = Make(0x80000100, "rig");
        target = Make(0x80000200, "target");
        target.Location = new Position(0x01D90105, 10, 20, 30, 0, 0, 0.6f, 0.8f);
        wo.CurrentMotionState = new Motion(MotionStance.NonCombat);
        setPhysicsObj = typeof(WorldObject).GetProperty("PhysicsObj").GetSetMethod(true);
        physicsObj = new PhysicsObj();

        switch (args[2])
        {
            case "dump": return Dump(args[3], args.Length > 4 ? int.Parse(args[4]) : 400000, args.Length > 5 ? int.Parse(args[5]) : 1);
            case "alloc": return Alloc(args.Length > 3 ? int.Parse(args[3]) : 2000000);
            case "race": return Race(args.Length > 3 ? int.Parse(args[3]) : 400000);
            default: Console.WriteLine("unknown mode"); return 2;
        }
    }

    static WorldObject Make(uint guid, string name)
    {
        var weenie = new ACE.Entity.Models.Weenie
        {
            WeenieClassId = 1, ClassName = name, WeenieType = WeenieType.Generic,
            PropertiesDID = new Dictionary<PropertyDataId, uint>(),
            PropertiesInt = new Dictionary<PropertyInt, int> { [PropertyInt.ItemType] = (int)ItemType.Misc },
            PropertiesFloat = new Dictionary<PropertyFloat, double>(),
            PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = name },
            PropertiesBool = new Dictionary<PropertyBool, bool>(),
        };
        return new GenericObject(weenie, new ObjectGuid(guid));
    }

    static float F() => (float)(rnd.NextDouble() * 400 - 200);
    static float Z() => rnd.Next(3) == 0 ? 0f : (float)(rnd.NextDouble() * 2 - 1);
    static float Speed() => rnd.Next(2) == 0 ? 1.0f : (float)(rnd.NextDouble() * 3);
    static Position RandomPosition() => new Position((uint)rnd.Next() | 0x00010001u, F(), F(), F(), Z(), Z(), Z(), Z());
    static MotionCommand Command() => Commands[rnd.Next(Commands.Length)];

    static void SetSequences()
    {
        foreach (var t in Types)
            wo.Sequences.SetSequence(t, new UShortSequence(rnd.Next(4) == 0 ? Edge[rnd.Next(Edge.Length)] : (ushort)rnd.Next(65536)));
    }

    static string Sequences()
    {
        var sb = new StringBuilder();
        foreach (var t in Types) sb.Append(((UShortSequence)wo.Sequences.GetSequence(t, 0)).CurrentValue.ToString("X4"));
        return sb.ToString();
    }

    static void RandomState()
    {
        wo.Location = RandomPosition();
        var hasPhysics = rnd.Next(5) != 0;
        setPhysicsObj.Invoke(wo, new object[] { hasPhysics ? physicsObj : null });
        physicsObj.Velocity = rnd.Next(2) == 0 ? Vector3.Zero : new Vector3(F(), F(), F());
        physicsObj.TransientState = rnd.Next(2) == 0 ? TransientStateFlags.OnWalkable | TransientStateFlags.Contact : 0;
        wo.Placement = rnd.Next(2) == 0 ? null : (Placement)rnd.Next(0, 120);
    }

    static Motion RandomMotion()
    {
        var stance = Stances[rnd.Next(Stances.Length)];
        Motion m;
        switch (rnd.Next(6))
        {
            case 0: m = new Motion(stance); break;
            case 1: m = new Motion(stance, Command(), Speed()); break;
            case 2: m = new Motion(wo, target, MovementType.MoveToObject); break;
            case 3: m = new Motion(wo, RandomPosition()); break;
            case 4: m = new Motion(wo, target, MovementType.TurnToObject); break;
            default: m = new Motion(wo, RandomPosition(), F()); break;
        }
        if (rnd.Next(3) == 0) m.Stance = stance;
        m.IsAutonomous = rnd.Next(3) == 0;
        m.MotionFlags = (MotionFlags)rnd.Next(4);
        if (rnd.Next(2) == 0) m.SetSidestepCommand(Command(), Speed());
        if (rnd.Next(2) == 0) m.SetTurnCommand(Command(), Speed());
        for (var k = rnd.Next(4) == 0 ? rnd.Next(1, 4) : 0; k > 0; k--) m.MotionState.AddCommand(wo, Command(), Speed());
        if (rnd.Next(2) == 0) m.TargetGuid = new ObjectGuid((uint)rnd.Next());
        m.RunRate = Speed();
        if (rnd.Next(2) == 0) m.DesiredHeading = F();
        var p = m.MoveToParameters;
        if (rnd.Next(2) == 0)
        {
            p.MovementParameters = (MovementParams)(uint)rnd.Next();
            p.DistanceToObject = F(); p.MinDistance = F(); p.FailDistance = F(); p.Speed = Speed(); p.WalkRunThreshold = F(); p.DesiredHeading = F();
        }
        return m;
    }

    static int problems;
    static long builtMessages, exactArrays;

    static void Problem(string text) { if (problems++ < 10) Console.WriteLine("PROBLEM    " + text); }

    /// <summary>The message as the send path reads it, where the build has that, checked against Data.</summary>
    static byte[] Bytes(GameMessage message, string what)
    {
        byte[] sent = null;
        if (dataLength != null && dataBuffer != null)
        {
            var length = (int)dataLength.GetValue(message);
            var buffer = (byte[])dataBuffer.GetValue(message);
            sent = buffer.AsSpan(0, length).ToArray();
            builtMessages++;
            if (buffer.Length == length) exactArrays++;
        }

        var stream = message.Data;
        if (!ReferenceEquals(stream, message.Data)) Problem($"{what}: Data gave two streams");
        if (stream.Position != stream.Length) Problem($"{what}: Data's position is {stream.Position} of {stream.Length}");
        var bytes = stream.ToArray();

        if (sent != null)
        {
            if (!sent.AsSpan().SequenceEqual(bytes)) Problem($"{what}: the send path reads {Convert.ToHexString(sent)}, Data has {Convert.ToHexString(bytes)}");
            // and once the stream exists
            var length = (int)dataLength.GetValue(message);
            var buffer = (byte[])dataBuffer.GetValue(message);
            if (!buffer.AsSpan(0, length).SequenceEqual(bytes)) Problem($"{what}: the send path reads other bytes once Data was read");
        }
        return bytes;
    }

    static readonly string[] Kinds = { "position", "sound", "script", "motion", "motion-data", "motion-sent-twice" };

    static int Dump(string file, int cases, int seed)
    {
        rnd = new Random(seed);
        var counts = new int[Kinds.Length];
        var lengths = new SortedDictionary<int, int>[Kinds.Length];
        for (var k = 0; k < Kinds.Length; k++) lengths[k] = new SortedDictionary<int, int>();

        using (var w = new StreamWriter(file, false, new UTF8Encoding(false), 1 << 16))
        {
            w.NewLine = "\n";
            for (var i = 0; i < cases; i++)
            {
                var kind = rnd.Next(10) switch { < 4 => 0, 4 => 1, 5 => 2, < 8 => 3, 8 => 4, _ => 5 };
                SetSequences();
                GameMessage message;
                string extra = "";
                switch (kind)
                {
                    case 0:
                        RandomState();
                        message = new GameMessageUpdatePosition(wo, rnd.Next(4) == 0);
                        break;
                    case 1:
                        message = rnd.Next(3) == 0 ? new GameMessageSound(new ObjectGuid((uint)rnd.Next()), (Sound)rnd.Next(0, 200))
                                                   : new GameMessageSound(new ObjectGuid((uint)rnd.Next()), (Sound)rnd.Next(0, 200), F());
                        break;
                    case 2:
                        message = rnd.Next(3) == 0 ? new GameMessageScript(new ObjectGuid((uint)rnd.Next()), (PlayScript)rnd.Next(0, 180))
                                                   : new GameMessageScript(new ObjectGuid((uint)rnd.Next()), (PlayScript)rnd.Next(0, 180), F());
                        break;
                    case 3:
                        message = new GameMessageUpdateMotion(wo, RandomMotion());
                        break;
                    case 4:
                        message = new GameMessageUpdateMotion(wo, new MovementData(wo, RandomMotion()));
                        break;
                    default:
                        var motion = new GameMessageUpdateMotion(wo, RandomMotion());
                        if (rnd.Next(2) == 0) extra = " first=" + Convert.ToHexString(Bytes(motion, Kinds[kind]));
                        motion.Send(wo, new MovementData(wo, RandomMotion()));      // public: writes a second body behind the first
                        message = motion;
                        break;
                }
                var bytes = Bytes(message, Kinds[kind]);
                // The longest of these messages is under 200 bytes. A fault that makes them grow must not fill the disk with the dump.
                if (bytes.Length > 4096) { Problem($"{Kinds[kind]}: case {i} is a message of {bytes.Length:N0} bytes; stopped"); break; }
                counts[kind]++;
                lengths[kind][bytes.Length] = lengths[kind].GetValueOrDefault(bytes.Length) + 1;
                w.Write(i); w.Write(' '); w.Write(Kinds[kind]); w.Write(" op="); w.Write(((uint)message.Opcode).ToString("X4")); w.Write(" g="); w.Write((int)message.Group);
                w.Write(' '); w.Write(Convert.ToHexString(bytes)); w.Write(" seq="); w.Write(Sequences()); w.Write(extra); w.Write('\n');
            }
        }

        for (var k = 0; k < Kinds.Length; k++)
            Console.WriteLine($"{Kinds[k],-18} {counts[k],9:N0} messages, {lengths[k].Count} lengths from {lengths[k].Keys.FirstOrDefault()} to {lengths[k].Keys.LastOrDefault()} B");
        if (builtMessages > 0) Console.WriteLine($"send path  {builtMessages:N0} reads, {exactArrays:N0} of them from an array of the message's length");
        Console.WriteLine($"dump       {file}  {cases:N0} messages  sha256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant()}");
        Console.WriteLine(problems == 0 ? "RESULT     no problem" : $"RESULT     {problems:N0} PROBLEMS");
        return problems == 0 ? 0 : 1;
    }

    static int Alloc(int n)
    {
        rnd = new Random(1);
        // a creature on the ground, moving and turned about one axis: the usual position update of a monster
        setPhysicsObj.Invoke(wo, new object[] { physicsObj });
        physicsObj.Velocity = new Vector3(1, 2, 0);
        physicsObj.TransientState = TransientStateFlags.OnWalkable | TransientStateFlags.Contact;
        wo.Placement = null;
        wo.Location = new Position(0x01D90105, 10, 20, 30, 0, 0, 0.6f, 0.8f);
        var guid = new ObjectGuid(0x80000300);
        var walk = new Motion(MotionStance.NonCombat, MotionCommand.WalkForward, 1.5f);
        var chase = new Motion(wo, target, MovementType.MoveToObject) { RunRate = 1.2f };
        var walkData = new MovementData(wo, walk);

        Measure("position update, moving", n, () => new GameMessageUpdatePosition(wo));
        physicsObj.Velocity = Vector3.Zero;
        Measure("position update, standing", n, () => new GameMessageUpdatePosition(wo));
        Measure("sound", n, () => new GameMessageSound(guid, Sound.HitFlesh1, 1.0f));
        Measure("script", n, () => new GameMessageScript(guid, PlayScript.SplatterMidLeftFront, 0.5f));
        Measure("motion, a forward command", n, () => new GameMessageUpdateMotion(wo, walk));
        Measure("motion, move to an object", n, () => new GameMessageUpdateMotion(wo, chase));
        Measure("motion, from movement data", n, () => new GameMessageUpdateMotion(wo, walkData));
        return 0;
    }

    static void Measure(string name, int n, Func<GameMessage> make)
    {
        var first = make();
        var length = Bytes(first, name).Length;
        for (var i = 0; i < 300000; i++) GC.KeepAlive(make());
        var bytes = new double[3]; var ns = new double[3];
        for (var round = 0; round < 3; round++)
        {
            var b0 = GC.GetAllocatedBytesForCurrentThread(); var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (var i = 0; i < n; i++) GC.KeepAlive(make());
            ns[round] = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalNanoseconds / n;
            bytes[round] = (GC.GetAllocatedBytesForCurrentThread() - b0) / (double)n;
        }
        Array.Sort(ns);
        Console.WriteLine($"{name,-28} {length,3} B long   {bytes[0],6:F1} B allocated   {ns[1],6:F1} ns (median of 3: {ns[0]:F1} to {ns[2]:F1})");
    }

    static int Race(int n)
    {
        rnd = new Random(1);
        setPhysicsObj.Invoke(wo, new object[] { physicsObj });
        wo.Location = new Position(0x01D90105, 10, 20, 30, 0, 0, 0.6f, 0.8f);
        const int threads = 4, batch = 2000;
        var messages = new GameMessage[batch];
        var expected = new byte[batch][];
        var seen = new MemoryStream[threads][];
        for (var t = 0; t < threads; t++) seen[t] = new MemoryStream[batch];
        long differentStreams = 0, wrongBytes = 0, done = 0;
        while (done < n)
        {
            for (var i = 0; i < batch; i++)
            {
                var id = new ObjectGuid((uint)rnd.Next());
                var volume = F();
                messages[i] = new GameMessageSound(id, Sound.HitFlesh1, volume);
                var e = new byte[16];
                BitConverter.TryWriteBytes(e.AsSpan(0), (uint)GameMessageOpcode.Sound); BitConverter.TryWriteBytes(e.AsSpan(4), id.Full);
                BitConverter.TryWriteBytes(e.AsSpan(8), (uint)Sound.HitFlesh1); BitConverter.TryWriteBytes(e.AsSpan(12), volume);
                expected[i] = e;
                // A fault that makes the messages grow must not fill the memory: read the length without making the stream
                if (dataLength != null && (int)dataLength.GetValue(messages[i]) != 16)
                {
                    Console.WriteLine($"race       a sound of {(int)dataLength.GetValue(messages[i]):N0} bytes; stopped");
                    Console.WriteLine("RESULT     PROBLEMS");
                    return 1;
                }
            }
            using var barrier = new Barrier(threads);
            var workers = new Thread[threads];
            for (var t = 0; t < threads; t++)
            {
                var mine = seen[t];
                workers[t] = new Thread(() =>
                {
                    barrier.SignalAndWait();
                    for (var i = 0; i < batch; i++) mine[i] = messages[i].Data;
                });
                workers[t].Start();
            }
            foreach (var w in workers) w.Join();
            for (var i = 0; i < batch; i++)
            {
                for (var t = 1; t < threads; t++) if (!ReferenceEquals(seen[0][i], seen[t][i])) { differentStreams++; break; }
                if (!seen[0][i].ToArray().AsSpan().SequenceEqual(expected[i])) wrongBytes++;
            }
            done += batch;
        }
        Console.WriteLine($"race       {done:N0} messages read by {threads} threads at once: {differentStreams:N0} gave different streams, {wrongBytes:N0} had wrong bytes");
        Console.WriteLine(differentStreams == 0 && wrongBytes == 0 ? "RESULT     no problem" : "RESULT     PROBLEMS");
        return differentStreams == 0 && wrongBytes == 0 ? 0 : 1;
    }
}
