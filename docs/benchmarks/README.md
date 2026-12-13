# Benchmarks for the measured deep dive (2026-11-25)

These are the harnesses behind `perf-physics.txt` Sections Q and R and
`perf-network.txt` Sections G and H. They are standalone console projects. They are not part of `ACE.sln`
and are not built by the solution.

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

The source tree was `Claude1` @ `867315772` / `0dfa403e0`, the state of upstream
master through #4553. The network harnesses build against master `fc77a7caf`
and were run on it on 2026-12-12: `net-e2e` and `net-transport` log through
Serilog as the server does (#4558), and `net-messages` has the known-player
list in master's shape (#4573).

#4600 (one receive thread per listener) and #4602 (the position update without a
`PositionPack`) were merged on 2026-12-13. The `*-master.txt` results are from before
them, and `net-e2e` and `net-transport` still name the listener's receive
`BeginReceiveFrom` in a label and two comments. The figures for #4600 in
`perf-network.txt` NT.2 come from `net-e2e` with a `paced` mode that is not in this
folder yet.

## Reading the results

- **Allocation figures are exact and deterministic.** They are measured with
  `GC.GetAllocatedBytesForCurrentThread`.
- **Timings are not absolute.** The original runs shared a 4-vCPU VM (8 vCPUs for
  the runs on master), so compare timings only as ratios within one run.
- **Run one benchmark process at a time.**
- **Let tiered compilation finish before measuring.** A benchmark that ends
  within ~100 ms measures Tier-0 code, where `Enum.HasFlag` boxes and shows
  phantom allocations. The harnesses warm up past tiering.
- **No dat files or database were used.**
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
| `net-e2e/` | H.A-H.6 | The real `Session`, `NetworkSession`, `NetworkManager` and `ConnectionListener` over loopback. Modes: `behave`, `tick`, `systemic`, `sendcost`, `flush`, `retained`, `broadcast`, `inbound`, `e2e`, `ack`, `types`; `./run-all.sh` runs them all. |
| `inbound-actions/` | IN.1-IN.11 | Real inbound handlers with a Player built by reflection over synthetic biotas. Modes: `appraise`, `find`, `move`, `proto`, `extra`, `count`. |
| `socket-checks/` | NT.2, H.A | Two small standalone programs: send cost by receive mode on the same socket, and whether a received `SocketAddress` equals a serialised endpoint. They need no ACE build. |

`net-e2e/results/`, `inbound-actions/results/` and `physics-e2e/results/` hold the
outputs of the runs the reports quote. The `*-master.txt` files there, and in
`net-transport/results/` and `net-messages/results/`, are the runs on master
(2026-12-12).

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

### net-transport

| Mode | What it measures |
|---|---|
| `inbound` | Real ClientPacket parsing against the span-based V2 and V3 prototypes. Packets are built with the server's own ServerPacket code and an ISAAC stream. |
| `outbound` | A verbatim copy of SendBundle / FlushPackets / SendPacketRaw against the serialise-once prototype, with byte-for-byte parity checks. |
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
