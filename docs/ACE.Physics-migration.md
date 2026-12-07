# ACE.Physics migration plan

For an agent working in `../ACE` (the `Mag-nus/ACE` fork). Three PRs, one per phase, each on its own branch from `origin/master`.
Follow `../CLAUDE.md` and ACE's own `CLAUDE.md`: branch with `--no-track`, never commit, keep each file's line endings and encoding, stage by file name, no worktrees on the share. The user commits, pushes and opens the PRs.

**Goal:** ACE's physics code in a library, `Source/ACE.Physics`, that ACE.Server uses and that a game client can use to move its character as the retail client does. Mag-ACClient copies it in, like the other ACE libraries. The design, the state of the port and the retail client's behavior are in [ACE.Physics.md](ACE.Physics.md).

**Where it stands** (ACE `origin/master` at `c5a9ad07e`, 2026-12-06; line numbers are that commit's and will drift, so find code by its text):

- **The projects exist and are empty** (#4580):
  - `ACE.Physics`: net10.0, Any CPU, `IsAotCompatible`, references `ACE.Common`, `ACE.DatLoader` and `ACE.Entity`.
  - `ACE.Physics.Tests`: MSTest, x64, references the library.
  - `ACE.Server` references the library. `ACE.sln`, the `Dockerfile` and AppVeyor's test script have both projects.
- **The code** is still in `Source/ACE.Server/Physics/`: 164 files, all in `ACE.Server.Physics.*` namespaces.
- **Physics edits are in progress.** ACE's checkout is on `transition-change`, with uncommitted changes to `Transition.cs`, `SpherePath.cs` and `BSP/BSPTree.cs`. Phase 1 moves and renames every physics file, so that work lands or is parked first.
- **`ace.networking-phase-1` is not merged.** It changes 9 of the 50 server files that phase 1 edits. Base each branch on master; whichever merges second has those conflicts.

**Baseline:** take it first, from a clean copy of master: the warnings of `dotnet build Source/ACE.sln`, and each test project's counts. ACE's `CLAUDE.md` lists the failures that come from the environment.

## Phase 1: move the code

The server behaves as it does now. The phase is file moves, namespace and `using` updates, accessibility changes, and the seams of step A. It fixes nothing.

**End state**

- `Source/ACE.Physics/` holds 163 of the 164 files, in the same sub-folders. Nothing is left in `Source/ACE.Server/Physics/`.
- Its namespaces are `ACE.Physics.*`. No type is left in an `ACE.Server.Physics` namespace.
- The library references nothing but `ACE.Common`, `ACE.Entity` and `ACE.DatLoader`.

**Rules**

- Three steps, A, B and C. The build and the tests pass at the end of each. Stop after each one and say what is ready to commit, so that the seams, the moves and the renames are three commits.
- When something in the physics code looks wrong, leave it and log it as ACE's `CLAUDE.md` says. A fix mixed into a move can't be reviewed.
- **The server pays nothing for the split.** That is the test of every seam: no new allocation, no second resolve of a weak reference, and flags that are read in loops stay data.
- **A seam is a member any host can answer,** never a test for the server's own subclass. Phase 3 gives a client its own.

**What was checked, and how**

- **The ties to the rest of the server are in 9 of the 164 files,** the ones step A names. Compiled inside master's `ACE.Physics` project, the folder's only errors are in those 9. With stand-ins for the server's types that had exactly the members step A lists, it compiled with no errors (at `97093ab2d`; the folder hasn't changed since).
- **The rename compiles.** After replacing `ACE.Server.Physics` with `ACE.Physics` in every file of the folder, the only new error was the one step A9 removes.
- **Names such as `Physics.Common.SetPosition`, written inside `ACE.Server.*`, still resolve** after the rename, through the `ACE` namespace. A sample with the same shape compiles, including `WorldManager`'s field named `Physics`.
- **Nothing in the folder is `internal`,** and every top-level type is `public`.
- **Outside the folder, 50 files name the physics namespaces:** 47 in `ACE.Server` and 3 in `ACE.Server.Tests/Physics`.
  - 41 have `using ACE.Server.Physics...` lines, 66 lines in all.
  - 9 have only partly qualified names. There are about 100 of those, 94 of them `Physics.Common.*` or `Physics.Animation.*`.
  - 16 lines read `WeenieObj.WorldObject`.
- **Not checked:**
  - `ACE.Server` was not built against the split library. The server side of every seam is untested.
  - The folder was not compiled under `IsAotCompatible`'s analyzers without errors, so step A10's list may be short.

### Step A: cut the ties, in place

Still one project. After this step nothing under `Source/ACE.Server/Physics/` names a type from the rest of `ACE.Server`.
Whatever leaves the folder goes to a namespace other than `ACE.Server.Physics`: step C depends on that.
This is the only step that can change what the server does or costs.

**A1. `BoundingBox.cs` stays with the server.** Only `Entity/ModelMesh.cs` and `Entity/Scenery.cs` use it. Move it to `Source/ACE.Server/Entity/`, namespace `ACE.Server.Entity`. `Collision/BBox.cs` is a different class, which the physics uses.

**A2. Split `Common/WeenieObject.cs`.** In the retail client `CWeenieObject` is an abstract class that the game supplies. Here the library keeps the base, and the server supplies a subclass that wraps a `WorldObject`.

- The base class stays: not sealed, constructor `protected`, with the flags (`IsPlayer`, `IsCreature`, `IsStorage`, `IsCorpse`, `IsMonster`, `IsCombatPet`, `IsFactionMob`, `Faction1Bits`, `FoeType`, `PlayerKillerStatus`), `DummyObject` and `SameFaction`.
  - The flags must stay as cheap to read as a field: `{ get; protected init; }` properties, or a protected constructor that takes them.
- A sealed subclass in `ACE.Server` (suggested: `ServerWeenieObject`, in `WorldObjects/`) takes `WorldObjectInfo`, `WorldObject`, the constructor's body and the logger. `WorldObject.cs:171` is the only place that makes one.
- `PotentialFoe` reads only the two objects' `CreatureType`. With the member that A4 adds it can stay in the base.
- Every other method that reads `WorldObject` becomes `virtual`, and its body moves to the subclass unchanged: `InqJumpVelocity`, `InqBurden`, `InqRunRate`, `IsImpenetrable`, `IsPK`, `IsPKLite`, `InqCollisionProfile`, both `DoCollision`, `DoCollisionEnd`, `OnMotionDone`, `OnMoveComplete`, `CanBypassMoveRestrictions`, `CanMoveInto`.
  - The base's body is what the method does today when `WorldObject` is null, since that is `DummyObject`'s case.
  - `OnMotionDone`, `OnMoveComplete` and `CanBypassMoveRestrictions` throw today on a null `WorldObject`. Find out whether `DummyObject` can reach them before choosing between a no-op and a throw, and say which you chose.
- The 16 lines elsewhere in the server that read `WeenieObj.WorldObject` keep working through an extension property in `ACE.Server` (C# 14, the default for net10.0) that casts to the subclass. If the user prefers no extension members, edit the 16 lines.

**A3. `PhysicsObj.cs`: replace each read of the server's objects with a call on `WeenieObj`.**

| Lines | What it reads now | On the base class |
|---|---|---|
| 103-112 | `WorldObject.Name`, or "NULL" without one | no name |
| 1307-1313 | a `SpellProjectile` entering the world, the `spell_projectile_ethereal` property, `SetProperty(Ethereal)` | not a projectile |
| 1341-1352 | no `WorldObject`: fail; else `WorldObject.ScatterPos` | no object, so fail, as `DummyObject` does now |
| 2289-2364 | `enqueue_objs`, `enqueue_obj`: `Player.TrackObject`, `LastTeleportTime`, `Teleporting`, `ActionChain` | nothing |
| 2391-2392 | `WorldObject.SyncLocation()` | nothing |
| 2410 | the known player's `WorldObject` is gone | gone |
| 2430 | `WorldObject is SpellProjectile` | false |
| 3491 | `WorldObject is Player player && player.LastContact` | false |
| 4276-4290, 4328 | no object, teleporting, or not | no object |

- Move the two `enqueue` bodies and `TeleportCreateObjectDelay` to the subclass whole; `PhysicsObj` keeps the methods and forwards.
- Where the code reads `WorldObject` once and uses it several times (4276-4290), keep it to one call, for instance one that returns a nullable. The reference is weak, and resolving it twice costs more and can give two answers.
- Line 1307 also reads `PropertyManager`. Fold that into the server's override.
- 1341-1352 decides whether an object can be given a position at all. A client's subclass must be able to say yes there.

**A4. `Common/ObjectMaint.cs`.**

- Four methods return server types: `GetVisibleObjectsValuesOfTypeCreature`, `GetKnownPlayersValuesAsPlayer`, `GetKnownObjectsValuesAsCreature`, `GetVisibleTargetsValuesOfTypeCreature`. Move them to `ACE.Server` as extension methods, so their callers (1, 8, 1 and 8) don't change.
  - The two with 8 callers are built on `GetKnownPlayersSnapshot()` and `GetVisibleTargetValuesSnapshot()`. Make those two public and move the bodies unchanged: no new allocation.
  - The other two hold the private lock. Rebuild them on `GetVisibleObjectsValuesWhere` and `GetKnownObjectsValuesWhere`, and check what their one caller each costs.
- Lines 1032-1033 read `WorldObject?.CreatureType` and test `WorldObject != null`: two more members on the weenie.

**A5. `Common/LScape.cs:58-64`.** In server mode `get_landblock` calls `LandblockManager.GetLandblock(...).PhysicsLandblock`. Replace the call with a static hook that the server sets where it makes the engine (`WorldManager.cs:53`). The client branch below it stays.

**A6. `Common/Landblock.cs:649`.** `SetAdjacents(List<Server.Entity.Landblock>)` has one caller, `LandblockManager.cs:695`. Take the server type out of the signature without a new list per call, for instance with a generic overload that takes a selector.

**A7. `Common/PhysicsTimer.cs`.** `CurrentTime` reads `Timers.PortalYearTicks`. Give it its own settable static, and set it where the server advances the clock (`WorldManager.cs:392`, the only writer) and once before the first read. The host owns the clock: a client sets it from its own loop.

- Today the first read initializes `Timers`, so the value is never 0. Find the earliest read at startup and in the tests, and make sure the first set comes before it.

**A8. `Animation/MovementParameters.cs:216`.** The constructor from the network's `MoveToParameters` has one caller, `Creature_Navigation.cs:356`. Replace it with one that takes the seven values; the caller passes the structure's fields. It must not run the parameterless constructor's defaults, which the current one doesn't.

**A9. `Animation/RawMotionState.cs:117`.** `SetState(Network.Structure.RawMotionState)` has one caller, `Player_Tick.cs:277`. Move it to `ACE.Server` as an extension method; the fields it sets are public.

**A10. Loggers.** `PhysicsObj.cs:32` and `Common/ObjCell.cs:19` make their logger with `MethodBase.GetCurrentMethod().DeclaringType`, which the library's `IsAotCompatible` analyzers are expected to warn about (IL2026). Use `typeof(PhysicsObj)` and `typeof(ObjCell)`, as `ACE.DatLoader` does. The logger's name is the same.

**Then** drop the `using` lines for `ACE.Server.Entity`, `ACE.Server.Entity.Actions`, `ACE.Server.Managers`, `ACE.Server.WorldObjects` and `ACE.Server.Network.Structure` from the physics files.

### Step B: move

- `git mv` every file and folder from `Source/ACE.Server/Physics/` to `Source/ACE.Physics/`.
- `git mv` the three files of `Source/ACE.Server.Tests/Physics/` to `Source/ACE.Physics.Tests/`. They use nothing but physics types.
  - They then run without the server, so nothing sets the clock or makes the engine for them. If one fails for that, leave it in `ACE.Server.Tests` and say so.
- Change no namespace yet. A library may hold the `ACE.Server.Physics` namespace, so this step builds with no other edit, and the commit is pure moves.
- The project files, `ACE.sln`, the `Dockerfile` and AppVeyor's script need nothing: #4580 did them.
- The analyzers now see the code. If they warn about more than A10 covers, list the warnings. Fix one only when the fix is a line and changes nothing; ask about the rest.

### Step C: rename

- In `Source/ACE.Physics/` and `Source/ACE.Physics.Tests/`, replace `ACE.Server.Physics` with `ACE.Physics` everywhere: namespaces, `using` lines, the alias in `PhysicsObj.cs`, doc comments. The tests' namespace becomes `ACE.Physics.Tests`.
- In the server's 38 files, replace it in the `using` lines, in place. Don't re-sort them.
- Leave the partly qualified names alone.

### Verify

- **After A:** the folder compiles alone. Extract it with the three libraries to the VM's own disk (`git archive`), copy it into `Source/ACE.Physics/`, and build that project: no errors, no stand-ins.
- **After A:** an A/B of master against the branch by the load-test process in ACE's `CLAUDE.md`. The expectation is no measurable change. If there is one, find the seam that costs it before going on.
- **After B:** `git diff -M --stat` against the commit of step A shows only renames at 100%.
- **After C:** `git grep "ACE\.Server\.Physics" -- Source` finds nothing.
- **After each step:** the solution builds with no new warnings, and the test counts match the baseline. After B the three physics test classes are counted in `ACE.Physics.Tests`.
- On Windows (the VM can't run the game client): the server starts, and a character logs in, moves, fights and teleports.

### What it breaks

- **Mods.** A Harmony mod compiled against `ACE.Server.Physics.*` stops loading: the types change assembly in step B and namespace in step C, and a type forwarder can't follow a namespace change. Mods need a rebuild with new `using` lines. Say so in the PR.
- **Log filters.** `PhysicsObj` and `ObjCell` log under their type names, which change with the namespace. The repo's own config files don't name them.

### For the user to decide

Each has a default, so the session isn't blocked.

- **Mods break** on the namespace change. Default: go ahead.
- **`WeenieObj.WorldObject` in server code:** a C# 14 extension property, or 16 edited lines. Default: the extension property.
- **Names** of the server's weenie class and the new members. Default: the session picks, and lists them when it stops after step A.

## Phase 2: tests, and what the server flag means

The server behaves the same. Start with characterization tests in `ACE.Physics.Tests`, against the phase 1 code. They pin what the server's physics does before anything about roles changes, and they must pass unchanged at the end of this phase and of phase 3.

- The engine is in server mode, the test sets the clock, and A5's hook loads landblocks from the dat files. Objects get a test subclass of the weenie.
- Tests that need the dat files are Inconclusive without them, as `DatTests.RequireDatFiles` makes the dat loader's.
- What to pin:
  - a landblock loads, outdoors and in a dungeon, and an object is placed in it;
  - `update_object` through a `MoveToPosition`: the path, and when it arrives;
  - a transition into a wall, up a step and off a ledge;
  - the server's path for a player: `set_request_pos`, then `update_object_server` and `update_object_server_new`;
  - what `ObjectMaint` holds as known and visible after a move across a landblock edge.

Then:

1. **Give render data its own flag.** `PhysicsEngine.Instance.Server` is read in 9 places and chooses three different things (the table is in [ACE.Physics.md](ACE.Physics.md#what-the-server-flag-chooses)): the server's bookkeeping, who owns the landblocks, and whether to build what only a renderer needs.
   - A client without a renderer, as Mag-ACClient's headless and terminal clients are, wants none of the three. With one flag it would build polygon tables for every model and read textures from the dat for every landblock.
   - Add a flag for the third group and read it there. The server, and client mode as it is today, do what they did.
   - `PhysicsObj.cs:3661` is in `set_frame`. It must stay a field read.
   - That line skips the part frames of objects without a physics BSP, and is commented "custom for server". Whether a client without a renderer can skip them too depends on what else reads a part's frame. Check before moving it to the new flag.
2. **Console writes.** 34 lines in 8 files of the folder begin with `Console.Write`. A terminal client can't have a library writing to its screen. Send each to its class's logger, or delete it if it is a debugging leftover. The server's messages then go to its log: say so in the PR.
3. **Leave phase 3 alone:** don't finish a client path here, and don't change how `update_object` steps.

**Verify:** everything from phase 1, the characterization tests, and the load-test A/B.

## Phase 3: client role

**Not started.** As with the network library's phase 3, it is written in Mag-ACClient's copy of the library first, against the retail client, and then carried into ACE for this PR.

It adds what a client needs without changing what the server does: each change is in a path the server never calls, or behind the role flag. What the client's character does, and what it sends, comes from the retail client and not from ACE's server code:

- [ACE.Physics.md](ACE.Physics.md): "Where the port stands for a client" and "Retail client behavior".
- `../acclient-AI-RE`: `docs/01-physics.md`, then `acclient.c`.
- Retail captures in `../resources/Logs Unpacked/`.

Cite the retail source in a short comment: `// retail: CPhysicsObj::update_object`.

1. **One character in a world.** An engine with `Server` false, landblocks from the dat files through `LScape`'s client branch, and a `PhysicsObj` for the character from its setup and motion table, with a client's weenie. `SetPosition` must succeed for it; without a `WorldObject` it fails today.
2. **Stepping.** `update_object` steps as retail's does in the client role, and as it does now for the server. The two differ in the gate and in the largest step.
   - `MaxQuantum`'s comment says retail's 0.2 s is "buggy with MoveToManager turning". Find that bug before the client role uses 0.2: it may be a defect in the port that the smaller step hides.
3. **The weenie's answers.** `CanJump`, `JumpStaminaCost`, `InqJumpVelocity` and `InqRunRate` become members a client can answer. Today `MotionInterp.jump` always fails, because `JumpStaminaCost` returns 0 and `jump_is_allowed` takes 0 as a refusal; the server doesn't call it. The client's subclass is Mag-ACClient's, from retail's `ACCWeenieObject`.
4. **Movement from the server.** `MovementManager.unpack_movement` is empty. Leave the wire to the host: add a method that takes the decoded event and does what retail's `MovementManager::unpack_movement` does with it.
   - `MoveToManager` has three changes for the server: it snaps the heading when it stops turning toward the target, it counts a move as arrived once it has passed within 1 m, and it tells the weenie when a move ends. Retail does none of them. Keep them for the server only.
5. **The leash.** Each position the server sends for the character goes to `ConstrainTo`. Fix `ConstraintManager.adjust_offset` ([ACE-ISSUES.md](ACE-ISSUES.md) #16).
6. **`Command/CommandInterpreter`.** It decides when the client sends its movement state and its position, and it hands control to the server and takes it back. ACE's copy is unfinished and nothing uses it. Finish it, with the sends as members the host overrides, as retail's `ACCmdInterp` overrides them.
7. **Other objects.** Give each a `PhysicsObj` at the position the server sends, so that the character collides with it. Gliding between positions needs `InterpolationManager`, which has never run (#16). Leave it until a graphical client needs it.

**In Mag-ACClient, not in the library:** reading the messages, retail's `SmartBox` rules for which message applies, the weenie, the sends, and the loop that sets the clock.

**Verify**

- **The server:** phase 2's tests pass unchanged, and the load-test A/B shows no change.
- **Captures:** a retail capture holds both sides. Replay what the server sent for the player's character and the movement states the client sent, and compare where the client role puts the character with the positions the retail client reported. This hasn't been tried, so how close it can get isn't known.
- **Live:** on the user's server, and only when the user says to connect: a character attacks something farther than 4 m away, walks to it as the server asks, and the server sees it arrive.
- **Wire:** when the client sends `MoveToState` and `AutonomousPosition`, against a retail capture.

**For the user to decide:** where `CommandInterpreter` lives. Default: the library, in `Command/`, where ACE already has it. The other choice is Mag-ACClient.Core, and deleting ACE's unused copy.

## Not part of these PRs

- **Fixes from [ACE-ISSUES.md](ACE-ISSUES.md):** each is its own PR, following that doc's process. #16 is the exception: only the client role runs that code, so phase 3 fixes it.
- **Speed-ups,** and anything from the `transition-change` work.
- **Renames.** `ServerObjectManager` and the `*_server` methods keep their names.
- **More than one world in a process.** The library's static state stays. Mag-ACClient's headless client, with its many sessions, solves that in its own code.
- **Mag-ACClient:** once the PRs merge, it copies `ACE.Physics` in, like the other ACE libraries.
