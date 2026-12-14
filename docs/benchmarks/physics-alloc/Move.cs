using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using PPosition = ACE.Server.Physics.Common.Position;

// move: puts a real Creature at every spawn point of the file and has them move as monsters do, on a scripted
// clock, with the server's own update (PhysicsObj.update_object, 60 calls a second):
//   one in four walks to points near its spawn point (the targets, so that they move),
//   two in four run to a target (MoveToObject with a monster's parameters), stick to it for a while, let go, again,
//   one in four turns to a target (TurnToObject).
// Every 0.1 s it writes a hash of every object's state: position, motion, move-to, target tracking (the watchers'
// last sent positions too), sticky and collision records. Two builds that behave alike write the same file.
// It also prints the bytes allocated by the updates, per creature and second of the scripted clock.
static class Move
{
    const double Dt = 1.0 / 60;
    static readonly MethodInfo setTicks = typeof(Timers).GetProperty("PortalYearTicks", BindingFlags.Public | BindingFlags.Static).GetSetMethod(true);
    static double now = 500_000_000.0;      // a fixed start, so that two runs see the same times
    static void Tick() { now += Dt; setTicks.Invoke(null, new object[] { now }); }

    static float P(string s) => BitConverter.UInt32BitsToSingle(uint.Parse(s, NumberStyles.HexNumber));
    static string B(float f) => BitConverter.SingleToUInt32Bits(f).ToString("X8");
    static string B(double d) => BitConverter.DoubleToUInt64Bits(d).ToString("X16");
    static string B(Vector3 v) => $"{B(v.X)}{B(v.Y)}{B(v.Z)}";
    static string B(PPosition p) => p == null ? "null" : $"{p.ObjCellID:X8}:{B(p.Frame.Origin)}:{B(p.Frame.Orientation.W)}{B(p.Frame.Orientation.X)}{B(p.Frame.Orientation.Y)}{B(p.Frame.Orientation.Z)}";

    static void Describe(StringBuilder sb, PhysicsObj o)
    {
        sb.Append(o.ID.ToString("X8")).Append(' ').Append(B(o.Position)).Append(" v ").Append(B(o.Velocity)).Append(" ts ").Append(((uint)o.TransientState).ToString("X"))
          .Append(o.IsAnimating ? " anim" : " still").Append(" cell ").Append(o.CurCell == null ? "null" : o.CurCell.ID.ToString("X8")).Append(" sh ").Append(o.NumShadowObjects);
        if (o.ShadowObjects != null) { ulong s = 0; foreach (var k in o.ShadowObjects.Keys) s += k; sb.Append(':').Append(s.ToString("X")); }
        var mtm = o.MovementManager?.MoveToManager;
        if (mtm != null)
            sb.Append(" mt ").Append((int)mtm.MovementType).Append(' ').Append(mtm.PendingActions.Count).Append(' ').Append(mtm.CurrentCommand.ToString("X")).Append(' ').Append(mtm.AuxCommand.ToString("X"))
              .Append(mtm.MovingAway ? " away " : " to ").Append(mtm.FailProgressCount).Append(mtm.Initialized ? " init " : " new ").Append(mtm.TopLevelObjectID.ToString("X8")).Append(' ')
              .Append(B(mtm.SoughtPosition)).Append(' ').Append(B(mtm.CurrentTargetPosition)).Append(' ').Append(B(mtm.PreviousDistance)).Append(' ').Append(B(mtm.PreviousDistanceTime));
        var mi = o.MovementManager?.MotionInterpreter;
        if (mi != null)
            sb.Append(" mi ").Append(mi.InterpretedState.CurrentStyle.ToString("X")).Append(' ').Append(mi.InterpretedState.ForwardCommand.ToString("X")).Append(' ').Append(B(mi.InterpretedState.ForwardSpeed))
              .Append(' ').Append(mi.InterpretedState.SideStepCommand.ToString("X")).Append(' ').Append(B(mi.InterpretedState.SideStepSpeed))
              .Append(' ').Append(mi.InterpretedState.TurnCommand.ToString("X")).Append(' ').Append(B(mi.InterpretedState.TurnSpeed));
        var tm = o.TargetManager;
        if (tm != null)
        {
            var ti = tm.TargetInfo;
            sb.Append(" tm ").Append(B(tm.LastUpdateTime));
            if (ti == null) sb.Append(" none");
            else sb.Append(' ').Append(ti.ContextID).Append(' ').Append(ti.ObjectID.ToString("X8")).Append(' ').Append((int)ti.Status).Append(' ').Append(B(ti.Radius)).Append(' ').Append(B(ti.Quantum))
                   .Append(' ').Append(B(ti.TargetPosition)).Append(' ').Append(B(ti.InterpolatedPosition)).Append(' ').Append(B(ti.InterpolatedHeading)).Append(' ').Append(B(ti.Velocity)).Append(' ').Append(B(ti.LastUpdateTime));
            if (tm.VoyeurTable != null)
                foreach (var v in tm.VoyeurTable.Values.OrderBy(v => v.ObjectID))
                    sb.Append(" vy ").Append(v.ObjectID.ToString("X8")).Append(' ').Append(B(v.Radius)).Append(' ').Append(B(v.Quantum)).Append(' ').Append(B(v.LastSentPosition));
        }
        var sm = o.PositionManager?.StickyManager;
        if (sm != null)
            sb.Append(" st ").Append(sm.TargetID.ToString("X8")).Append(sm.Initialized ? " init " : " new ").Append(B(sm.TargetRadius)).Append(' ').Append(B(sm.TargetPosition)).Append(' ').Append(B(sm.StickyTimeoutTime));
        if (o.CollisionTable != null)
            foreach (var c in o.CollisionTable.OrderBy(c => c.Key))
                sb.Append(" co ").Append(c.Key.ToString("X8")).Append(c.Value.Ethereal ? " e " : " s ").Append(B(c.Value.TouchedTime));
        sb.Append('\n');
    }

    class Actor
    {
        public ACE.Server.WorldObjects.Creature Wo; public PhysicsObj Obj; public int Role; public PPosition Home; public List<Actor> Targets;
        public double NextAt; public int Phase; public Actor Target; public bool Combat;
    }

    static readonly float[] Speeds = { 1.0f, 1.0f, 0.7f, 1.4f };

    static MovementParameters MonsterParams(bool turnTo, float speed)
    {
        // as Monster_Navigation.GetMovementParameters
        var mvp = new MovementParameters();
        mvp.Speed = speed;
        mvp.Flags &= ~MovementParamFlags.CanWalk;
        if (!turnTo) mvp.Flags |= MovementParamFlags.FailWalk | MovementParamFlags.UseFinalHeading | MovementParamFlags.Sticky | MovementParamFlags.MoveAway;
        return mvp;
    }

    public static void Run(string datDir, string spawnFile, string outFile, double seconds)
    {
        setTicks.Invoke(null, new object[] { now });
        var lines = File.ReadLines(spawnFile).Select(l => l.Split(' ')).ToList();
        var max = int.Parse(Environment.GetEnvironmentVariable("RIG_MAX") ?? "100000");

        // the motion tables are the spawn file's last column (fetch writes it)
        var motionTables = new Dictionary<uint, uint>();
        foreach (var f in lines) { var m = f.Length > 11 ? uint.Parse(f[11], NumberStyles.HexNumber) : 0; if (m != 0) motionTables[uint.Parse(f[10])] = m; }
        if (motionTables.Count == 0) { Console.WriteLine("the spawn file has no motion tables: make it with this rig's fetch"); return; }

        ACE.DatLoader.DatManager.Initialize(datDir, true, true);
        var engine = new PhysicsEngine(new ObjectMaint(), new SmartBox());      // as WorldManager.Initialize does
        engine.Server = true;

        var actors = new List<Actor>();
        uint guid = 0x80000100;
        int notPlaced = 0;
        foreach (var f in lines)
        {
            if (actors.Count >= max) break;
            var wcid = uint.Parse(f[10]);
            if (!motionTables.TryGetValue(wcid, out var mtable)) { notPlaced++; continue; }
            var weenie = new ACE.Entity.Models.Weenie
            {
                WeenieClassId = wcid, ClassName = "rig", WeenieType = WeenieType.Creature,
                PropertiesDID = new Dictionary<PropertyDataId, uint> { [PropertyDataId.Setup] = uint.Parse(f[8], NumberStyles.HexNumber), [PropertyDataId.MotionTable] = mtable },
                PropertiesInt = new Dictionary<PropertyInt, int> { [PropertyInt.PhysicsState] = (int)(PhysicsState.Gravity | PhysicsState.ReportCollisions), [PropertyInt.ItemType] = (int)ItemType.Creature },
                PropertiesFloat = new Dictionary<PropertyFloat, double> { [PropertyFloat.DefaultScale] = P(f[9]) },
                PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "rig" },
                PropertiesBool = new Dictionary<PropertyBool, bool>(),
                PropertiesSkill = new Dictionary<Skill, ACE.Entity.Models.PropertiesSkill>(),
                PropertiesAttribute = new Dictionary<PropertyAttribute, ACE.Entity.Models.PropertiesAttribute>(),
                PropertiesAttribute2nd = new Dictionary<PropertyAttribute2nd, ACE.Entity.Models.PropertiesAttribute2nd>(),
            };
            try
            {
                var wo = new ACE.Server.WorldObjects.Creature(weenie, new ACE.Entity.ObjectGuid(guid++));
                wo.Location = new ACE.Entity.Position(uint.Parse(f[0], NumberStyles.HexNumber), P(f[1]), P(f[2]), P(f[3]), P(f[5]), P(f[6]), P(f[7]), P(f[4]));
                wo.InitPhysicsObj();
                var obj = wo.PhysicsObj;
                if (!wo.AddPhysicsObj() || obj == null || obj.CurCell == null) { notPlaced++; continue; }
                obj.UpdateTime = PhysicsTimer.CurrentTime;
                actors.Add(new Actor { Wo = wo, Obj = obj });
            }
            catch (Exception) { notPlaced++; }
        }
        // everything comes to rest on the floor
        for (var t = 0.0; t < 2.0; t += Dt) { Tick(); foreach (var a in actors) a.Obj.update_object(); }

        // roles within each landblock, in the file's order
        foreach (var g in actors.GroupBy(a => a.Obj.Position.ObjCellID >> 16))
        {
            var list = g.ToList();
            var walkers = new List<Actor>();
            for (var i = 0; i < list.Count; i++) { list[i].Role = i % 4 == 0 ? 0 : i % 4 == 3 ? 2 : 1; if (list[i].Role == 0) walkers.Add(list[i]); }
            foreach (var a in list) { a.Targets = walkers; a.Home = new PPosition(a.Obj.Position); }
        }
        Console.WriteLine($"{actors.Count} creatures in {actors.Select(a => a.Obj.Position.ObjCellID >> 16).Distinct().Count()} landblocks, {notPlaced} not placed; " +
                          $"{actors.Count(a => a.Role == 0)} walk, {actors.Count(a => a.Role == 1)} chase and stick, {actors.Count(a => a.Role == 2)} turn");

        var rng = new Random(20261213);
        long walks = 0, chases = 0, arrived = 0, sticks = 0, turns = 0, threw = 0, updates = 0, stances = 0, animTurn = 0;
        long alloc = 0, lateAlloc = 0, lateUpdates = 0;
        var sw = new System.Diagnostics.Stopwatch();
        var sha = SHA256.Create();
        using var w = new StreamWriter(outFile);
        var steps = (int)(seconds / Dt);
        var sb = new StringBuilder();
        for (var step = 0; step < steps; step++)
        {
            Tick();
            // what a creature decides: the stand-in for Monster_Tick
            foreach (var a in actors)
            {
                if (now < a.NextAt) continue;
                var o = a.Obj;
                try
                {
                    if (a.Role == 0)
                    {
                        if (o.IsMovingTo()) { a.NextAt = now + 0.25; continue; }
                        var pos = new PPosition(a.Home);
                        var ang = rng.NextSingle() * MathF.Tau; var len = 1.0f + rng.NextSingle() * 4.0f;
                        pos.Frame.Origin += new Vector3(MathF.Cos(ang) * len, MathF.Sin(ang) * len, 0);
                        var mvp = new MovementParameters(); mvp.DistanceToObject = 0.6f; mvp.Speed = Speeds[rng.Next(Speeds.Length)];
                        if (!o.IsMovingOrAnimating) o.UpdateTime = PhysicsTimer.CurrentTime;
                        o.MoveToPosition(pos, mvp);
                        walks++; a.NextAt = now + 0.5 + rng.NextDouble() * 2.0;
                    }
                    else if (a.Role == 1)
                    {
                        if (a.Targets.Count == 0) { a.NextAt = double.MaxValue; continue; }
                        if (a.Phase == 0)
                        {
                            a.Target = a.Targets[rng.Next(a.Targets.Count)];
                            if (a.Target == a) { a.NextAt = now + 0.25; continue; }
                            o.MoveToObject(a.Target.Obj, MonsterParams(false, Speeds[rng.Next(Speeds.Length)]));
                            o.UpdateTime = PhysicsTimer.CurrentTime;
                            chases++; a.Phase = 1; a.NextAt = now + 0.2;
                        }
                        else if (a.Phase == 1)
                        {
                            // a stance change while it turns on its way, so that an animation plays during the turn
                            var aux = o.MovementManager?.MoveToManager?.AuxCommand ?? 0;
                            if (aux != 0 && o.IsMovingTo() && rng.Next(3) == 0)
                            {
                                a.Combat = !a.Combat;
                                a.Wo.ExecuteMotion(new Motion(a.Combat ? MotionStance.HandCombat : MotionStance.NonCombat), false);
                                stances++; a.NextAt = now + 0.2; continue;
                            }
                            // a monster gives a chase up after a few seconds and starts again
                            if (o.IsMovingTo() && rng.Next(20) != 0) { a.NextAt = now + 0.2; continue; }
                            if (!o.IsMovingTo()) arrived++; else o.cancel_moveto();
                            o.stick_to_object(a.Target.Obj.ID);
                            sticks++; a.Phase = 2; a.NextAt = now + 0.5 + rng.NextDouble() * 1.5;
                        }
                        else
                        {
                            o.unstick_from_object();
                            a.Phase = 0; a.NextAt = now + 0.1 + rng.NextDouble() * 0.5;
                        }
                    }
                    else
                    {
                        if (a.Targets.Count == 0) { a.NextAt = double.MaxValue; continue; }
                        if (o.IsMovingTo()) { a.NextAt = now + 0.2; continue; }
                        o.TurnToObject(a.Targets[rng.Next(a.Targets.Count)].Obj, MonsterParams(true, Speeds[rng.Next(Speeds.Length)]));
                        o.UpdateTime = PhysicsTimer.CurrentTime;
                        turns++; a.NextAt = now + 0.5 + rng.NextDouble() * 1.5;
                    }
                }
                catch (Exception ex) { threw++; if (threw <= 5) Console.WriteLine($"decide threw {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"); a.NextAt = now + 1; }
            }

            // how often the move-to iterator meets a turn while an animation plays
            foreach (var a in actors) { var m = a.Obj.MovementManager?.MoveToManager; if (m != null && m.AuxCommand != 0 && a.Obj.IsAnimating && a.Obj.IsMovingTo()) animTurn++; }

            var a0 = GC.GetAllocatedBytesForCurrentThread();
            sw.Start();
            foreach (var a in actors)
            {
                try { a.Obj.update_object(); }
                catch (Exception ex) { threw++; if (threw <= 5) Console.WriteLine($"update threw {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"); }
            }
            sw.Stop();
            var d = GC.GetAllocatedBytesForCurrentThread() - a0;
            alloc += d; updates += actors.Count;
            if (step >= steps / 2) { lateAlloc += d; lateUpdates += actors.Count; }

            if (step % 6 == 5)
            {
                sb.Clear();
                foreach (var a in actors) Describe(sb, a.Obj);
                w.WriteLine($"{step + 1} {Convert.ToHexString(sha.ComputeHash(Encoding.ASCII.GetBytes(sb.ToString())))[..32]}");
            }
        }
        w.Write(sb.ToString());
        GC.KeepAlive(actors);
        Console.WriteLine($"{seconds:F0} s: {walks:N0} walks, {chases:N0} chases ({arrived:N0} arrived), {sticks:N0} sticks, {turns:N0} turn-tos, {stances:N0} stance changes in a turn ({animTurn:N0} updates began turning and animating), {threw:N0} threw");
        long vy = 0, co = 0, moving = 0;
        foreach (var a in actors) { vy += a.Obj.TargetManager?.VoyeurTable?.Count ?? 0; co += a.Obj.CollisionTable?.Count ?? 0; if (a.Obj.IsMovingTo()) moving++; }
        Console.WriteLine($"at the end: {moving} moving to, {vy} watchers in the tables, {co} collision records");
        var dbg = typeof(ObjCell).GetField("DbgLoops");
        if (dbg != null)
        {
            long G(string n) => (long)typeof(ObjCell).GetField(n).GetValue(null);
            Console.WriteLine($"find_cell_list: {G("DbgCalls"):N0} calls, {G("DbgLoops"):N0} reached the loop over {G("DbgCells"):N0} cells, {G("DbgRemovals"):N0} of them took a cell out");
        }
        if (updates == 0) return;
        Console.WriteLine($"second half: {lateAlloc * 60.0 / Math.Max(1, lateUpdates):N0} B allocated per creature and second");
        Console.WriteLine($"all: {alloc * 60.0 / updates:N0} B per creature and second, {sw.Elapsed.TotalMilliseconds * 1000 / updates:N2} us an update call (JIT warm-up included)");
    }
}
