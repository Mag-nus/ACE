# Benchmarks for physics and networking

These are the harnesses behind `perf-physics.txt` Sections Q to S and
`perf-network.txt` Sections G and H. They are standalone console projects. They are not
part of `ACE.sln` and are not built by the solution. They measure `ACE.Server/Physics` and
`ACE.Server/Network`, which branch `server-migration` replaces with the libraries
ACE.Physics and ACE.Networking: most of them go when that branch is merged.

## Building

Each project references a **Release build of ACE.Server** through the MSBuild
property `AceBin`. By default that is `Source/ACE.Server/bin/Release/net10.0`,
which is where a plain `dotnet build` of the project writes.

**Check which build you are measuring.** Visual Studio and solution builds write
to `Source/ACE.Server/bin/x64/Release/net10.0` instead, so the two folders can
hold builds of different ages. Sections Q and G were measured against a stale
build in the `x64` folder by mistake (see `perf-physics.txt` R.C). The hot paths
had not changed, and the key figures were re-run on a current build, but look at
the DLL's timestamp before trusting a number.

```
cd Source
dotnet build ACE.Server/ACE.Server.csproj -c Release

cd ../docs/benchmarks/<project>
dotnet build -c Release
dotnet bin/Release/net10.0/<Project>.dll <mode>
```

To point a project at another build, pass `-p:AceBin=/path/to/bin`.

**On master today** (6c95d9667, checked 2026-12-24): every project builds, but for
`physics-core/AB/B`, which needs a patched ACE.Server, and `RefScan`, which names a version
of the SDK (see physics-core below). Every mode was started there and runs, but for
`physics-alloc`'s `fetch`, which was not tried. No figures were taken.

**What the stored results were run on:**
- The first pass: `Claude1` @ `867315772` / `0dfa403e0`, master through #4553.
- The `*-master.txt` files, but for those of `net-wire`, `net-msg` and `physics-alloc`
  (their sections name the commits): master `fc77a7caf` (2026-12-12). That is before #4600 (one
  receive thread per listener), #4602 to #4604 (the position update, the send path, the
  messages built without a stream) and #4605 (five physics allocations).
- `net-e2e/results/listener-master.txt` and `listener-pr4600.txt`: the runs of 2026-12-13
  that `perf-network.txt` NT.2 quotes, on `fc77a7caf` and on #4600.

The copies of server code in `net-transport` and `net-e2e/docs-copies` (`LegacySession` and
the like) are of the send path before #4603: the "before" of a comparison, not today's
server.

## Reading the results

- **Allocation figures are exact and deterministic.** They are measured with
  `GC.GetAllocatedBytesForCurrentThread`.
- **Timings are not absolute.** The original runs shared a 4-vCPU VM (8 vCPUs for
  the runs on master), so compare timings only as ratios within one run.
- **Run one benchmark process at a time.**
- **Let tiered compilation finish before measuring.** A benchmark that ends
  within ~100 ms measures Tier-0 code, where `Enum.HasFlag` boxes and shows
  phantom allocations. The harnesses warm up past tiering.
- **No dat files or database were used**, but by `net-msg` and `physics-alloc`.
  - Physics geometry is fed to the real dat parsers as synthetic byte streams.
  - Messages are built with a stub WorldObject and an uninitialised Session.
  - Where a real type could not be constructed, the code was copied verbatim
    into the harness, as each report says.

## Projects

| Project | Findings | Modes |
|---|---|---|
| `net-transport/` (Bench) | NT.1-NT.12 | `inbound`, `outbound`, `tick`, `socket`, `micro` |
| `net-messages/` (Probe) | NM.1-NM.12 | `sizes`, `parts`, `proto`, `caps`, `fanout`, `ench`, `inbound` |
| `physics-core/Bench` | PC.1-PC.14 | `sizes`, `spherepath`, `physobj`, `aframe`, `coll`, `log`, `lock`, `proto`, `pool`, `collend`, `objsize` (no argument runs all, ~5 min) |
| `physics-geom/` (GeomBench) | PG.1-PG.12 | `mem`, `math`, `poly`, `cache`, `box`, `setup`, `bsp`, `lookup`, `celllist` |

## Projects added by the review pass (Sections R and H)

| Project | Findings | What it runs |
|---|---|---|
| `physics-tickloop/` | R.1 | The real `WorldObject.UpdateObjectPhysics` over 1,000-300,000 stub objects that take the early-outs. No arguments. |
| `landblock-lock/` | R.2 | The real `LandblockManager.GetLandblock` on 1, 2 and 4 threads, against a read lock and a lock-free read. No arguments. |
| `physics-e2e/` | R.3, R.4 | Real `PhysicsObj.update_object` end to end on synthetic terrain, with each proposed fix built from a source diff. See below. |
| `net-e2e/` | H.A-H.6 | The real `Session`, `NetworkSession`, `NetworkManager` and `ConnectionListener` over loopback. Modes: `behave`, `tick`, `systemic`, `sendcost`, `flush`, `retained`, `broadcast`, `inbound`, `e2e`, `ack`, `types`, `paced` (e2e at a fixed packet rate), `shutdown` (the listeners stopped, and their socket closed), `built` (one frequent message, made and sent: NM.3); `./run-all.sh` runs them all. It runs on builds from before and after #4603 (`PacketCache.cs`). |
| `inbound-actions/` | IN.1-IN.11 | Real inbound handlers with a Player built by reflection over synthetic biotas. Modes: `appraise`, `find`, `move`, `proto`, `extra`, `count`. |
| `socket-checks/` | NT.2, H.A | Two small standalone programs: send cost by receive mode on the same socket, and whether a received `SocketAddress` equals a serialised endpoint. They need no ACE build. |
| `net-wire/` (wirerig) | #4603 (G.C, "THE SEND PATH"), NM.3, `bugs-network.txt` F.7, I.11-I.13 | The real `NetworkSession` of any ACE build over loopback, to compare what two builds send. Modes: parity (a dump of every datagram), `stress`, `alloc`. See below. |
| `net-msg/` (msgrig) | NM.3 | The four most frequent messages of any ACE build for random states, to compare the bytes two builds make. Modes: `dump`, `alloc`, `race`. See below. |
| `physics-alloc/` (physrig) | #4605 (`perf-physics.txt` F.8, S.6-S.8) | The real physics of any ACE build over the dat files: creatures that walk, chase, stick and turn on a scripted clock, and scripted moves indoors, to compare what two builds do and what they allocate. Modes: `move`, `transit`, `sizes`, `fetch`. See below. |

`net-e2e/results/`, `inbound-actions/results/` and `physics-e2e/results/` hold the
outputs of the runs the reports quote.

### physics-e2e

By default this harness takes no `AceBin`. It builds its own copies of ACE.Server from a
copy of the repo's `Source/` folder, one per proposed fix:

```
cd docs/benchmarks/physics-e2e
./run_all.sh                       # everything, one process at a time, about 25 minutes
python3 make_variants.py           # only rebuild the variant DLLs (into variants/, from srcbuild/)
./build.sh                         # only rebuild the run directories (out/<variant>/)
dotnet out/base/PhysE2E.dll list   # scenario names
dotnet out/base/PhysE2E.dll measure a
dotnet out/pg1/PhysE2E.dll measure a
```

- `variants/<name>/source.diff` is each fix as a source diff, written against the
  code before #4560. Master has each fix in some form except `pg7`, the only diff
  that still applies (`git apply -p1` from the repo root). `pc2naive` is the
  deliberately wrong version used as a negative control.
- `results/measure-master.txt`, `count-master.txt` and `ab-master.txt` are the runs on
  master (2026-12-12). For those the harness was built once against a Release build
  of ACE.Server, with no variants:
  `dotnet build PhysE2E.csproj -c Release -p:AceBin=<ACE.Server bin folder>
  -p:UseAsp=true -o out/master`.
- `walk --dump` and `walk --compare` run the identical-results check.
- `checks` and `los` are the runs behind `bugs-physics.txt` (2026-12-12): the real
  methods of M.1, G.9 and G.13, and the real `IsDirectVisible` for Q.3. `checks` also
  runs the stationary ballistic solver straight above the shooter, which #4599 changed.
  `variants/h2clear/source.diff` is the shadow dictionary's one-line `Clear()` against
  the master of that day (master has it since #4599), and
  `results/bugs-2026-12-12.txt` has the outputs, with the `measure` and `walk` runs on
  that master and on the fix.
- Count calls with `DOTNET_JitNoInline=1`. A Harmony prefix is bypassed wherever
  the JIT inlined its target.
- Set `ACE_SRC` to use a source tree other than `../../../Source`.

### net-wire

Made on 2026-12-13 for the send-path change (#4603). It is compiled against
one build (`AceBin`) and loads the ACE assemblies of the folder given on the command
line, so one binary runs against master's build and a branch's:

```
dotnet bin/Release/net10.0/wirerig.dll <ACE build dir> <dump file> [sessions = 60] [steps = 400] [seed = 1] [full]
dotnet bin/Release/net10.0/wirerig.dll <ACE build dir> stress [seconds = 15] [sessions = 4] [seed = 1]
dotnet bin/Release/net10.0/wirerig.dll <ACE build dir> alloc [updates = 200000]
```

- **Parity.** 29 scripted scenarios and random sessions, with the key seeds and the
  server's time pinned. Every datagram is checked by the rig's own parser (`Wire.cs`,
  no ACE code) and written to the dump. Two builds send the same bytes when their dumps
  are the same file (`cmp`). A dump is the same from run to run; a line `TIMING` means
  an `Update` took over 5 ms and let a second bundle out, and that dump does not compare.
- **`stress`.** On each session one thread in `Update`, three enqueueing, a client
  thread that acknowledges, asks for retransmissions and puts every message back
  together, and one thread that enqueues the same message object to every session.
- **`alloc`.** Bytes allocated and time for `EnqueueSend` + `Update`, and the bytes a
  packet holds in the retransmission cache, for eight kinds of send.
  `results/alloc-master.txt` (c19a46bc6) and `results/alloc-pr4603.txt` are the three
  runs of each build that #4603 was judged by.
- The rig sets private members of `NetworkSession` by name: `nextSend`, `nextAck`,
  `nextResync`, `lastCachedPacketPruneTime`, `LastRequestForRetransmitTime`, the setter
  of `Timers.PortalYearTicks` and `SocketManager.listeners`.
- `mutate.py` plants 22 one-line faults in a copy of master's send path, one at a time,
  and runs the rig on each: `results/mutate.txt` (all 22 caught, 3 of them only by the
  dump). Its paths are the test VM's.
- **Kind 3 messages** (added for #4604) are built before their constructor where the rig
  was compiled for a build that has that constructor: `dotnet build -c Release
  -p:Built=true -p:AceBin=<that build>`. Compiled without it they are stream messages of
  the same bytes, so the dump of an older build (plain rig) and of one with #4604 (rig
  with `Built`) must be the same file. The two variants share the output folder: build one,
  run it, then build the other, or build from a copy of the folder. A quarter of the
  random messages and half of the stress mode's are kind 3, and the stress mode reads
  `Data` of shared messages while they are sent.
- The rig's dumps changed with kind 3 and its scenario (28 scenarios before it).

### net-msg

Made on 2026-12-13 for the messages built before their constructor (#4604).
Like `net-wire` it is compiled against one build and loads the ACE assemblies of the
folder given on the command line. Run it from a folder with the server's `Config.js`; it
loads the dat files to make its world objects and needs no database.

```
dotnet bin/Release/net10.0/msgrig.dll <ACE build dir> <dat dir> dump <file> [cases = 400000] [seed = 1]
dotnet bin/Release/net10.0/msgrig.dll <ACE build dir> <dat dir> alloc [messages = 2000000]
dotnet bin/Release/net10.0/msgrig.dll <ACE build dir> <dat dir> race [messages = 400000]
```

- **`dump`.** The position update, the sound, the script and the motion update (from a
  `Motion`, from a `MovementData`, and with its public `Send` called again) for random
  states, with the object's nine sequences set before and written after. Two builds make
  the same messages when their dumps are the same file. On a build that has
  `GameMessage.DataLength` and `DataBuffer`, each message is read through them first, as
  the send path does, and then through `Data`; the two must agree.
- **`alloc`.** Bytes allocated and time for one message of seven kinds.
  `results/alloc-master.txt` (c19a46bc6) and `results/alloc-pr4604.txt` are the three
  runs of each build that `perf-network.txt` NM.3 quotes.
- **`race`.** Four threads read `Data` of the same new message at once and must get one
  stream.
- `mutate.py` plants 14 one-line faults in the changed source, one at a time, and runs
  this rig, `net-wire` and the unit tests on each: `results/mutate.txt` (13 caught; the
  14th changes `NetworkBundle.CurrentSize`, which nothing reads). Its paths are the test
  VM's.
- **Caps.** One of those faults makes every message carry all the earlier ones. The
  first run with it wrote a 15 GB dump and then held 12 GB in `race`. `dump` now stops at
  a message over 4,096 bytes, `race` at a sound that is not 16 bytes, and `mutate.py`
  limits its children to 1 GB a file and 3 GB of heap. Keep such caps in any rig that
  faults are planted in.

### physics-alloc

Made on 2026-12-13 for the five small physics allocation changes (#4605).
Like `net-wire` it is compiled against one build and loads the ACE assemblies of the
folder given on the command line. It reads the dat files and needs no database and no
`Config.js`, but for `fetch`.

```
dotnet bin/Release/net10.0/physrig.dll <ACE build dir> move <dat dir> spawns.txt <out file> [seconds = 60]
dotnet bin/Release/net10.0/physrig.dll <ACE build dir> transit <dat dir> spawns.txt <out file> [rounds = 40]
dotnet bin/Release/net10.0/physrig.dll <ACE build dir> sizes
dotnet bin/Release/net10.0/physrig.dll <ACE build dir> fetch <spawn file>
```

- **`spawns.txt`** is 560 indoor spawn points of creatures, 70 from each of the eight
  landblocks that have the most, with each creature's setup, scale, weenie class and
  motion table. `fetch` wrote it from the world database; run that mode from a folder with
  the server's `Config.js`.
- **`move`.** A real `Creature` at every spawn point, updated by
  `PhysicsObj.update_object` 60 times a second on a scripted clock. One in four walks to
  points near its spawn point. Two in four run to one of those (`MoveToObject` with a
  monster's parameters), stick to it for a while and let go. One in four turns to one
  (`TurnToObject`). Some change stance in the middle of a turn. Every 0.1 s the rig writes
  a hash of every object's state, and at the end the states: position, motion, move-to,
  target tracking with each watcher's last sent position, sticky state and collision
  records. It prints the bytes the updates allocated per creature and second.
- **`transit`.** A physics object at every spawn point, moved by scripted random steps
  through `PhysicsObj.transition` and `SetPositionInternal`, as the server's update moves
  it. The rig writes what each move ended as. `RIG_PLAYERS=8` gives every 8th object a
  player's guid, so that it keeps what it sees. The last part hides neighbours in a
  cell's visible-cell map (its keys are the cell numbers without the landblock), so that
  `ObjCell.find_cell_list` takes cells out of its list. No move of the rig makes it do
  that.
- Two builds do the same when their out files are the same (`cmp`). A build writes the
  same file in every run.
- **`sizes`.** The bytes of one object of each kind that the change is about.
- `results/rig-master.txt` (11fb77938) and `results/rig-pr4605.txt` are the three runs of
  each build that #4605 was judged by, with the md5 of each out file.
  `results/sizes.txt` is `sizes` on both builds.
- `mutate.py` plants 24 one-line faults in a copy of the changed source, one at a time,
  and runs `move` (60 s), `transit` (400 rounds, with and without players) and the unit
  tests on each: `results/mutate.txt` (21 caught; of the other three, two change nothing
  in ACE and one is in a line the change leaves alone). `mutate.py count` builds counters
  into `find_cell_list` instead: `results/count-cells.txt`. Its paths are the test VM's,
  and it caps its children at 1 GB a file and 3 GB of heap.
- The rig calls the setter of `Timers.PortalYearTicks` by reflection: that is its clock.
- The allocation figures are of the second half of a run. The first updates run
  unoptimised code, which allocates where the optimised code does not.

### net-transport

| Mode | What it measures |
|---|---|
| `inbound` | Real ClientPacket parsing against the span-based V2 and V3 prototypes. Packets are built with the server's own ServerPacket code and an ISAAC stream. |
| `outbound` | A verbatim copy of SendBundle / FlushPackets / SendPacketRaw as they were before #4603, against the serialise-once prototype, with byte-for-byte parity checks. |
| `tick` | The idle session tick, the P.4 fix exactly as written, and the dirty-mask prototype; also a sweep of the Parallel.ForEach degree of parallelism. |
| `socket` | Loopback UDP: APM receive, `ReceiveFromAsync(SocketAddress)` and a blocking `ReceiveFrom` thread; `SendTo` with an EndPoint against a SocketAddress. |
| `micro` | Hash32, IsEnabled, the dispatch closure, params arrays, bundle reuse, retransmit-cache ack variants and statistics contention. |

### net-messages

`declared_caps.txt` lists every message type's declared capacity. `caps` runs the
reflection scan behind NM.2. `proto` checks each prototype for byte identity
before measuring it.

### physics-geom

`celllist` uses Harmony to count real `LScape.get_landcell` calls and to emulate
the PG.1 one-line fix.

### physics-core

- `Bench/results.txt` is the output of the run behind Section Q.
- `Bench/TransitionPoolProto.cs` holds the PC.1 pooled-Reset prototype and its
  reflection diff.
- `AB/` is the PC.4 class-against-struct A/B. `Shared/AB.cs` is compiled twice:
  - `A/` builds it against the normal ACE.Server.
  - `B/` builds it against an ACE.Server compiled from a copy of `Source/` with
    `aframe-struct/aframe-struct.patch` applied. Pass that build's path as
    `-p:StructAceServer=/path/to/ACE.Server.dll`.
  - `results-class.txt` and `results-struct.txt` are the original outputs.
- `aframe-struct/` holds:
  - the patch, which applies cleanly to `867315772` with `git apply`;
  - the compile-error lists, for a plain struct and with `ref this` mutators;
  - the Roslyn scan output (`scan_AFrame.txt`, `scan_Position.txt`) that
    PC.2-PC.5 cite.
- `RefScan/` is the Roslyn semantic scan. It references the SDK's own Roslyn
  assemblies by absolute path, so adjust `RefScan.csproj` for your SDK version.
  Usage:
  `dotnet bin/Release/net10.0/RefScan.dll <Source/ACE.Server dir> <ACE bin dir> <output dir>`
