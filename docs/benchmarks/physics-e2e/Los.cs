using System;
using System.Numerics;

using ACE.Entity.Enum;
using ACE.Server.Physics;

/// <summary>
/// bugs-physics.txt Q.3: does the real WorldObject.IsDirectVisible see through an object whose physics ID is 0
/// (every scenery and static dat object: Landblock.cs:267, :493, EnvCell.cs:389)?
/// </summary>
public static class Los
{
    static PhysicsObj Obstacle(World.Region r, float gx, float gy, uint id)
    {
        // A scenery object is PhysicsObj.makeObject(setup, 0, false) with DatObject = true (Landblock.cs:267-280).
        // The harness's setups have no part boxes, which the static registration needs, so the obstacle is made by the
        // harness's factory (makeObject(setup, id, true), a stub weenie that is neither creature nor player) and entered
        // into the world. The two obstacles differ only in their ID.
        var o = Objects.Make(Scenarios.SetupSphereOnly, PhysicsState.ReportCollisions, creature: false, monster: false, guidOverride: id);
        o.DatObject = true;
        if (!Objects.Place(o, r, gx, gy, 0)) throw new Exception("obstacle not placed");
        return o;
    }

    public static void Run()
    {
        Scenarios.BuildWorlds();
        // the line-of-sight object's setup (the server uses 0x02000124, an arrow): one small sphere
        World.SeedSetup(new World.SetupSpec { Id = 0x02000124, Parts = 1, Spheres = new[] { (Vector3.Zero, 0.1f) }, AllowFreeHeading = true, Height = 0.2f, Radius = 0.1f, StepUp = 0.01f, StepDown = 0.01f });

        var r = Scenarios.Flat;
        var watcher = Objects.Make(Scenarios.SetupCreature, Scenarios.CreatureState, creature: true, monster: true, movementManager: true);
        var target = Objects.Make(Scenarios.SetupCreature, Scenarios.CreatureState, creature: true, monster: true, movementManager: true);
        Console.WriteLine($"placed watcher {Objects.Place(watcher, r, 300f, 300f, 0)}, target {Objects.Place(target, r, 310f, 300f, 0)} (10 m apart, same landblock)");
        var w = watcher.WeenieObj.WorldObject;
        var t = target.WeenieObj.WorldObject;

        Console.WriteLine($"nothing between them:                         IsDirectVisible = {w.IsDirectVisible(t)}");

        var o0 = Obstacle(r, 305f, 300f, 0);
        Console.WriteLine($"sphere obstacle half way, physics ID 0:       IsDirectVisible = {w.IsDirectVisible(t)}   (obstacle ID {o0.ID:X}, shadows in {o0.ShadowObjects.Count} cell(s), spheres {o0.PartArray.GetNumSphere()})");
        o0.DestroyObject();

        Console.WriteLine($"obstacle removed:                             IsDirectVisible = {w.IsDirectVisible(t)}");

        var o1 = Obstacle(r, 305f, 300f, 0x70000001);
        Console.WriteLine($"same obstacle, physics ID 0x70000001:         IsDirectVisible = {w.IsDirectVisible(t)}   (obstacle ID {o1.ID:X}, shadows in {o1.ShadowObjects.Count} cell(s))");
        o1.DestroyObject();
    }
}
