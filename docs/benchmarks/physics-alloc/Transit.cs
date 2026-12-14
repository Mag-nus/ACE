using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using PPosition = ACE.Server.Physics.Common.Position;

// fetch:   the indoor spawn points of creatures in the landblocks that have the most of them, with each creature's
//          setup, scale and motion table. The only mode that reads the world database.
// transit: puts a physics object at every spawn point and moves each one a number of times by a scripted random step,
//          through PhysicsObj.transition and SetPositionInternal as the server's update does. Writes what every move
//          ended as. Run it against two builds and compare the files: the physics gave the same result or it did not.
static class Transit
{
    public static void Fetch(string outFile)
    {
        ACE.Common.ConfigManager.Initialize("Config.js");
        using var ctx = new ACE.Database.Models.World.WorldDbContext();
        ctx.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var creatures = ctx.WeeniePropertiesInt.Where(r => r.Type == 1 && r.Value == 16).Select(r => r.ObjectId);      // ItemType.Creature
        var setups = ctx.WeeniePropertiesDID.Where(r => r.Type == 1 && creatures.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);   // PropertyDataId.Setup
        var scales = ctx.WeeniePropertiesFloat.Where(r => r.Type == 39).ToDictionary(r => r.ObjectId, r => r.Value);   // PropertyFloat.DefaultScale
        var mtables = ctx.WeeniePropertiesDID.Where(r => r.Type == 2 && creatures.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);   // PropertyDataId.MotionTable
        var inst = ctx.LandblockInstance.Where(i => (i.ObjCellId & 0xFFFF) >= 0x100).ToList().Where(i => setups.ContainsKey(i.WeenieClassId)).ToList();
        var blocks = inst.GroupBy(i => i.ObjCellId >> 16).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Take(8).ToList();
        using var w = new StreamWriter(outFile);
        foreach (var b in blocks)
            foreach (var i in b.OrderBy(i => i.Guid).Take(70))
                w.WriteLine(string.Join(" ", new[] { i.ObjCellId.ToString("X8"), F(i.OriginX), F(i.OriginY), F(i.OriginZ), F(i.AnglesW), F(i.AnglesX), F(i.AnglesY), F(i.AnglesZ),
                    setups[i.WeenieClassId].ToString("X8"), F((float)scales.GetValueOrDefault(i.WeenieClassId, 1.0)), i.WeenieClassId.ToString(), mtables.GetValueOrDefault(i.WeenieClassId).ToString("X8") }));
        Console.WriteLine($"{blocks.Count} landblocks: {string.Join(", ", blocks.Select(b => $"{b.Key:X4} ({b.Count()})"))}");
    }
    // a build with mutate.py's counters in find_cell_list says how often its loop ran and took a cell out
    static void Counters(string what)
    {
        if (typeof(ObjCell).GetField("DbgLoops") == null) return;
        long G(string n) => (long)typeof(ObjCell).GetField(n).GetValue(null);
        Console.WriteLine($"{what}: {G("DbgCalls"):N0} calls, {G("DbgLoops"):N0} reached the loop over {G("DbgCells"):N0} cells, {G("DbgRemovals"):N0} of them took a cell out");
    }
    static string F(float f) => BitConverter.SingleToUInt32Bits(f).ToString("X8");
    static float P(string s) => BitConverter.UInt32BitsToSingle(uint.Parse(s, NumberStyles.HexNumber));

    static string Describe(PhysicsObj o)
    {
        var p = o.Position;
        return $"{p.ObjCellID:X8} {F(p.Frame.Origin.X)} {F(p.Frame.Origin.Y)} {F(p.Frame.Origin.Z)} {F(p.Frame.Orientation.W)} {F(p.Frame.Orientation.X)} {F(p.Frame.Orientation.Y)} {F(p.Frame.Orientation.Z)}" +
               $" cell {(o.CurCell == null ? "null" : o.CurCell.ID.ToString("X8"))} ts {(uint)o.TransientState:X} cp {F(o.ContactPlane.Normal.X)} {F(o.ContactPlane.Normal.Y)} {F(o.ContactPlane.Normal.Z)} {F(o.ContactPlane.D)} {o.ContactPlaneCellID:X8}" +
               $" v {F(o.Velocity.X)} {F(o.Velocity.Y)} {F(o.Velocity.Z)} sh {o.NumShadowObjects}" + Col(o) + (Players > 0 ? Vis(o) : "");
    }

    // the collision records (the clock stands still in this rig, so their times say nothing) and the cells with a shadow
    static string Col(PhysicsObj o)
    {
        ulong cs = 0, ss = 0; int e = 0;
        if (o.CollisionTable != null) foreach (var c in o.CollisionTable) { cs += c.Key; if (c.Value.Ethereal) e++; }
        if (o.ShadowObjects != null) foreach (var k in o.ShadowObjects.Keys) ss += k;
        return $":{ss:X} co {o.CollisionTable?.Count ?? 0} {cs:X} {e}";
    }

    // RIG_PLAYERS=n gives every n-th object a player's guid, so that it keeps a list of what it sees (the player's
    // path through enter_cell_server). Then every line also says what the object sees and which players know it.
    static readonly int Players = int.Parse(Environment.GetEnvironmentVariable("RIG_PLAYERS") ?? "0");
    static string Vis(PhysicsObj o)
    {
        var m = o.ObjMaint;
        if (m == null) return " vis none";
        ulong vs = 0, ks = 0;
        var v = m.GetVisibleObjectsValues(); foreach (var x in v) vs += x.ID;
        var k = m.GetKnownPlayersValues(); foreach (var x in k) ks += x.ID;
        return $" vis {v.Count} {vs:X} kp {k.Count} {ks:X} vt {m.GetVisibleTargetsCount()}";
    }

    public static void Run(string datDir, string spawnFile, string outFile, int rounds)
    {
        ACE.DatLoader.DatManager.Initialize(datDir, true, true);
        var engine = new PhysicsEngine(new ObjectMaint(), new SmartBox());      // as WorldManager.Initialize does
        engine.Server = true;

        var objs = new List<PhysicsObj>();
        var keep = new List<object>();
        using var w = new StreamWriter(outFile);
        uint guid = 0x80000100;
        int placed = 0, failed = 0;
        foreach (var line in File.ReadLines(spawnFile))
        {
            var f = line.Split(' ');
            var cell = uint.Parse(f[0], NumberStyles.HexNumber);
            var frame = new AFrame(new Vector3(P(f[1]), P(f[2]), P(f[3])), new Quaternion(P(f[5]), P(f[6]), P(f[7]), P(f[4])));
            // a real world object, made and put into the world as Landblock.AddWorldObjectInternal does it
            PhysicsObj obj = null;
            bool ok;
            guid++;
            try
            {
                var weenie = new ACE.Entity.Models.Weenie
                {
                    WeenieClassId = uint.Parse(f[10]), ClassName = "rig", WeenieType = ACE.Entity.Enum.WeenieType.Generic,
                    PropertiesDID = new Dictionary<ACE.Entity.Enum.Properties.PropertyDataId, uint> { [ACE.Entity.Enum.Properties.PropertyDataId.Setup] = uint.Parse(f[8], NumberStyles.HexNumber) },
                    PropertiesInt = new Dictionary<ACE.Entity.Enum.Properties.PropertyInt, int> { [ACE.Entity.Enum.Properties.PropertyInt.PhysicsState] = (int)(ACE.Entity.Enum.PhysicsState.Gravity | ACE.Entity.Enum.PhysicsState.ReportCollisions) },
                    PropertiesFloat = new Dictionary<ACE.Entity.Enum.Properties.PropertyFloat, double> { [ACE.Entity.Enum.Properties.PropertyFloat.DefaultScale] = P(f[9]) },
                    PropertiesString = new Dictionary<ACE.Entity.Enum.Properties.PropertyString, string> { [ACE.Entity.Enum.Properties.PropertyString.Name] = "rig" },
                    PropertiesBool = new Dictionary<ACE.Entity.Enum.Properties.PropertyBool, bool>(),
                };
                var asPlayer = Players > 0 && (guid - 1) % (uint)Players == 0;
                var wo = new ACE.Server.WorldObjects.GenericObject(weenie, new ACE.Entity.ObjectGuid(asPlayer ? guid - 1 - 0x30000000 : guid - 1));
                wo.Location = new ACE.Entity.Position(cell, frame.Origin.X, frame.Origin.Y, frame.Origin.Z, frame.Orientation.X, frame.Orientation.Y, frame.Orientation.Z, frame.Orientation.W);
                wo.InitPhysicsObj();
                obj = wo.PhysicsObj;
                ok = wo.AddPhysicsObj() && wo.PhysicsObj != null && wo.PhysicsObj.CurCell != null;
                keep.Add(wo);
            }
            catch (Exception ex) { ok = false; w.WriteLine($"place {guid - 1:X8} threw {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"); }
            if (obj == null) { failed++; continue; }
            if (ok) { placed++; objs.Add(obj); } else failed++;
            w.WriteLine($"place {guid - 1:X8} {ok} {Describe(obj)}");
        }
        Console.WriteLine($"placed {placed}, not placed {failed}");

        var rng = new Random(20261202);
        long moves = 0, noTransition = 0, threw = 0, cellChanges = 0;
        var sha = SHA256.Create();
        var sw = new System.Diagnostics.Stopwatch();
        long alloc = 0, lateAlloc = 0, lateMoves = 0;
        for (int round = 0; round < rounds; round++)
        {
            var sb = new StringBuilder();
            foreach (var obj in objs)
            {
                // most steps are short, some are long enough to cross a portal or to run into a wall
                var len = rng.Next(10) == 0 ? 6.0f : rng.NextSingle() * 1.5f;
                var ang = rng.NextSingle() * MathF.Tau;
                var newPos = new PPosition(obj.Position);
                newPos.Frame.Origin += new Vector3(MathF.Cos(ang) * len, MathF.Sin(ang) * len, 0);
                newPos.Frame.Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, ang);
                var before = obj.Position.ObjCellID;
                moves++;
                var a0 = GC.GetAllocatedBytesForCurrentThread();
                sw.Start();
                string result;
                try
                {
                    var transit = obj.transition(obj.Position, newPos, false);
                    if (transit != null && transit.SpherePath.CurCell != null)
                    {
                        obj.SetPositionInternal(transit);
                        result = "ok";
                    }
                    else
                    {
                        noTransition++;
                        result = transit == null ? "none" : "nocell";
                    }
                    Transition.Release(transit);
                }
                catch (Exception ex) { threw++; result = "threw " + ex.GetType().Name; }
                sw.Stop();
                alloc += GC.GetAllocatedBytesForCurrentThread() - a0;
                if (round >= rounds / 2) { lateAlloc += GC.GetAllocatedBytesForCurrentThread() - a0; lateMoves++; }
                if (obj.Position.ObjCellID != before) cellChanges++;
                sb.Append(result).Append(' ').Append(Describe(obj)).Append('\n');
            }
            w.WriteLine($"round {round} {Convert.ToHexString(sha.ComputeHash(Encoding.ASCII.GetBytes(sb.ToString())))[..24]}");
            if (round == rounds - 1) w.Write(sb.ToString());
        }
        // find_cell_list takes a cell out of a list that does not load cells when the cell is not among the visible
        // cells of the position's cell. Here no such cell comes up by itself, so this part hides the neighbours: for
        // every object indoors, the cells a 4 m sphere touches, then the same with each neighbour hidden, then with all.
        long lists = 0, one = 0, more = 0, farLists = 0;
        Counters("find_cell_list in the moves");
        string Cells(PhysicsObj o, Sphere s) { var ca = new CellArray(); ca.SetStatic(); ObjCell.find_cell_list(o.Position, s, ca, null); return ca.NumCells + ":" + string.Join(",", ca.Cells.Keys.OrderBy(k => k).Select(k => k.ToString("X8"))); }
        foreach (var obj in objs)
        {
            if ((obj.Position.ObjCellID & 0xFFFF) < 0x100 || ObjCell.GetVisible(obj.Position.ObjCellID) is not EnvCell vis) continue;
            var s = new Sphere(new Vector3(0, 0, 1.0f), 4.0f);
            var all = Cells(obj, s);
            var ids = all[(all.IndexOf(':') + 1)..].Split(',').Select(x => uint.Parse(x, NumberStyles.HexNumber)).Where(id => id != vis.ID).ToList();
            var line = new StringBuilder($"cells {obj.ID:X8} {vis.ID:X8} {all}");
            var hidden = new List<(uint, EnvCell)>();
            foreach (var id in ids)
            {
                var key = id & 0xFFFF;      // the map's keys are the cell numbers without the landblock (EnvCell.build_visible_cells)
                if (!vis.VisibleCells.TryGetValue(key, out var cell)) continue;
                vis.VisibleCells.Remove(key);
                try { line.Append(" -").Append(id.ToString("X8")).Append('=').Append(Cells(obj, s)); lists++; one++; }
                finally { vis.VisibleCells.Add(key, cell); }
                hidden.Add((key, cell));
            }
            if (hidden.Count > 1)
            {
                foreach (var (id, _) in hidden) vis.VisibleCells.Remove(id);
                try { line.Append(" -all=").Append(Cells(obj, s)); lists++; more++; }
                finally { foreach (var (id, cell) in hidden) vis.VisibleCells.Add(id, cell); }
            }
            // the cells that are not behind one of this cell's own portals come into the list through a neighbour,
            // so hidden together they are taken out together
            var far = hidden.Where(h => !vis.Portals.Any(p => p.OtherCellId == h.Item1)).ToList();
            if (far.Count > 1)
            {
                foreach (var (id, _) in far) vis.VisibleCells.Remove(id);
                try { line.Append(" -far").Append(far.Count).Append('=').Append(Cells(obj, s)); lists++; farLists++; }
                finally { foreach (var (id, cell) in far) vis.VisibleCells.Add(id, cell); }
            }
            w.WriteLine(line.ToString());
        }
        Console.WriteLine($"cell lists with a hidden neighbour: {one:N0} with one, {more:N0} with all, {farLists:N0} with two or more that are not next to the cell");
        // A PhysicsObj holds its world object weakly. Without this the optimised loop lets the world objects go at the
        // next collection, and an object whose "player" is gone drops it from its tables: at a time no two runs share.
        GC.KeepAlive(keep);
        Console.WriteLine($"{moves:N0} moves, {noTransition:N0} without a transition, {threw:N0} threw, {cellChanges:N0} changed cell");
        Counters("find_cell_list in all");
        if (moves == 0) return;
        // the first rounds run unoptimised code, which allocates where the optimised code does not (Enum.HasFlag boxes)
        Console.WriteLine($"second half of the rounds: {lateAlloc / Math.Max(1, lateMoves):N0} B allocated per move");
        Console.WriteLine($"{alloc / moves:N0} B allocated and {sw.Elapsed.TotalMilliseconds * 1000 / moves:N1} us per move (all rounds, JIT warm-up included)");
    }
}
