using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Collision;
using ACE.Server.Physics.Combat;
using ACE.Server.Physics.Common;

// sizes: the bytes one object of each kind costs, from the thread's allocation counter
static class Sizes
{
    static object keep;
    static void Measure(string name, Func<object> make)
    {
        const int N = 1_000_000;
        for (var i = 0; i < 20000; i++) keep = make();
        var a0 = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < N; i++) keep = make();
        Console.WriteLine($"{name,-58} {(GC.GetAllocatedBytesForCurrentThread() - a0) / (double)N,6:F1} B");
    }
    public static void Run()
    {
        var pos = new Position(0x01D90105);
        var info = new TargetInfo(0, 1, 0.5f, 0.5) { TargetPosition = pos, InterpolatedPosition = pos };
        Measure("MovementParameters", () => new MovementParameters());
        Measure("Position (a copy)", () => new Position(pos));
        Measure("TargetInfo (new, no positions)", () => new TargetInfo(0, 1, 0.5f, 0.5));
        Measure("TargetInfo (a copy, with its two positions)", () => new TargetInfo(info));
        Measure("CollisionRecord", () => new CollisionRecord(1.0, false));
        Measure("List<uint> (empty)", () => new List<uint>());
        for (var n = 1; n <= 3; n++)
        {
            var cells = new Dictionary<uint, ObjCell>();
            for (uint i = 0; i < n; i++) cells.Add(i + 1, null);
            Measure($"Dictionary<uint, ObjCell>.Values.ToList(), {n} cell(s)", () => cells.Values.ToList());
        }
    }
}
