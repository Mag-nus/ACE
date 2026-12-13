using System;
using System.Numerics;

using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Collision;

/// <summary>
/// bugs-physics.txt, pass of 2026-12-12: M.1, G.2, G.9 and G.13 on the real methods of the ACE.Server build the harness
/// was built against. Nothing here needs the harness's world.
/// </summary>
public static class Checks
{
    static float Deg(double r) => (float)(r * 180 / Math.PI);
    static float AngleBetween(Vector3 a, Vector3 b) => Deg(Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f)));

    // Frame::set_vector_heading -> Frame::euler_set_rotate(x, 0, z, 0) of the 2013 client, written out
    static Quaternion Client(Vector3 d)
    {
        d = Vector3.Normalize(d);
        var z = -(float)(((450.0 - Math.Atan2(d.Y, d.X) * 180 / Math.PI) % 360.0) * Math.PI / 180);
        var x = (float)Math.Asin(d.Z);
        float cx = MathF.Cos(x * 0.5f), sx = MathF.Sin(x * 0.5f), cz = MathF.Cos(z * 0.5f), sz = MathF.Sin(z * 0.5f);
        return new Quaternion(sx * cz, sx * sz, cx * sz, cx * cz);
    }

    public static void Run()
    {
        Console.WriteLine("G.9  AFrame.set_vector_heading (real method) against the client's formula; forward = the frame's +Y axis");
        Console.WriteLine("     heading (yaw deg, pitch deg)   server: angle forward-to-heading, forward.Z    client formula: angle, forward.Z");
        foreach (var (yaw, pitch) in new[] { (0f, 0f), (0f, 30f), (90f, 30f), (45f, -20f), (200f, 60f), (310f, -45f) })
        {
            double yr = yaw * Math.PI / 180, pr = pitch * Math.PI / 180;
            var d = new Vector3((float)(Math.Sin(yr) * Math.Cos(pr)), (float)(Math.Cos(yr) * Math.Cos(pr)), (float)Math.Sin(pr));
            var f = new AFrame();
            f.set_vector_heading(d);
            var fs = Vector3.Transform(Vector3.UnitY, f.Orientation);
            var fc = Vector3.Transform(Vector3.UnitY, Client(d));
            Console.WriteLine($"     ({yaw,5:F0}, {pitch,5:F0})                    {AngleBetween(fs, d),8:F2} deg   {fs.Z,7:F3}                      {AngleBetween(fc, d),8:F2} deg   {fc.Z,7:F3}   (heading.Z {d.Z:F3})");
        }
        Console.WriteLine("     proposed fix CreateFromAxisAngle(UnitZ, zRot) * CreateFromAxisAngle(UnitX, xRot) against the client's formula:");
        float worst = 0;
        var rnd = new Random(1);
        for (int i = 0; i < 100000; i++)
        {
            var d = Vector3.Normalize(new Vector3((float)(rnd.NextDouble() * 2 - 1), (float)(rnd.NextDouble() * 2 - 1), (float)(rnd.NextDouble() * 2 - 1)));
            var zDeg = 450.0f - (float)(Math.Atan2(d.Y, d.X) * 180 / Math.PI);
            var zRot = -(float)((zDeg % 360.0f) * Math.PI / 180);
            var xRot = (float)Math.Asin(d.Z);
            var fix = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, zRot) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, xRot);
            var c = Client(d);
            var diff = MathF.Min((fix - c).Length(), (fix + c).Length());
            worst = MathF.Max(worst, diff);
            var fwd = Vector3.Transform(Vector3.UnitY, fix);
            worst = MathF.Max(worst, (fwd - d).Length());
        }
        Console.WriteLine($"     100,000 random headings: worst difference from the client's quaternion or from the heading {worst:E2}");
        var f2 = new AFrame();
        f2.set_vector_heading(new Vector3(0, 0.0001f, 1.0000001f));
        Console.WriteLine($"     heading (0, 0.0001, 1.0000001): orientation {f2.Orientation}");
        var up = new Vector3(0, 0, 1.0000001f);
        Console.WriteLine($"     Math.Asin(1.0000001f) = {Math.Asin(1.0000001f)}; after NormalizeCheckSmall the Z of (0,0,1.0000001) is {Vector3.Normalize(up).Z:R}");

        Console.WriteLine("M.1  CollisionInfo.SetSlidingNormal / SetCollisionNormal (real methods)");
        var ci = new CollisionInfo();
        ci.SetSlidingNormal(new Vector3(0.1f, 0, 0.995f));
        Console.WriteLine($"     SetSlidingNormal((0.1, 0, 0.995)): stored {ci.SlidingNormal}, length {ci.SlidingNormal.Length():F4}");
        ci.SetCollisionNormal(new Vector3(0, 3, 4));
        Console.WriteLine($"     SetCollisionNormal((0, 3, 4)): stored {ci.CollisionNormal}, length {ci.CollisionNormal.Length():F4}");

        Console.WriteLine("G.2  Trajectory.solve_ballistic_arc, stationary target straight above the shooter (real method)");
        var n = Trajectory.solve_ballistic_arc(new Vector3(10, 10, 0), 20f, new Vector3(10, 10, 5), 9.8f, out var s0, out var s1, out var t0, out var t1);
        Console.WriteLine($"     returns {n}; s0 = {s0}; t0 = {t0}");

        Console.WriteLine("G.13 AFrame.Equals (real method)");
        var a = new AFrame(); var b = new AFrame();
        b.Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.5f);
        Console.WriteLine($"     same origin, orientation turned by 1.5 rad: Equals = {a.Equals(b)}");
    }
}
