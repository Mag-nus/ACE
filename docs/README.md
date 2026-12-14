# ACE Codebase Audit — Report Index

Read-only review of the ACEmulator codebase (~330,000 lines, 12 subsystems).
Nothing in the source tree was modified; these documents are analysis only.

**Date:** 2026-07-25 · **Reviewed at:** branch `combined` · **Last verified:** 2026-11-23 against `master` (`799a0d096`, through #4549)

**Scope:** open findings only. Resolved findings have been removed, so finding
IDs are non-contiguous within each report.

**Structure:** exactly one bug report and one performance report per subsystem.
Each file is self-contained — findings are stated in full where they live, not
deferred to another document.

---

## The 24 reports

| Subsystem | Bugs | Performance |
|---|---|---|
| ACE.Server/Network | [bugs-network.txt](bugs-network.txt) | [perf-network.txt](perf-network.txt) |
| ACE.Server/Managers | [bugs-managers.txt](bugs-managers.txt) | [perf-managers.txt](perf-managers.txt) |
| ACE.Server/Entity | [bugs-entity-server.txt](bugs-entity-server.txt) | [perf-entity-server.txt](perf-entity-server.txt) |
| ACE.Server/WorldObjects | [bugs-worldobjects.txt](bugs-worldobjects.txt) | [perf-worldobjects.txt](perf-worldobjects.txt) |
| ACE.Server/Factories | [bugs-factories.txt](bugs-factories.txt) | [perf-factories.txt](perf-factories.txt) |
| ACE.Server/Command | [bugs-command.txt](bugs-command.txt) | [perf-command.txt](perf-command.txt) |
| ACE.Server/Physics | [bugs-physics.txt](bugs-physics.txt) | [perf-physics.txt](perf-physics.txt) |
| ACE.Database | [bugs-database.txt](bugs-database.txt) | [perf-database.txt](perf-database.txt) |
| ACE.DatLoader | [bugs-datloader.txt](bugs-datloader.txt) | [perf-datloader.txt](perf-datloader.txt) |
| ACE.Entity (shared) | [bugs-entity-shared.txt](bugs-entity-shared.txt) | [perf-entity-shared.txt](perf-entity-shared.txt) |
| ACE.Adapter | [bugs-adapter.txt](bugs-adapter.txt) | [perf-adapter.txt](perf-adapter.txt) |
| ACE.Common | [bugs-common.txt](bugs-common.txt) | [perf-common.txt](perf-common.txt) |

Physics received more passes than any other subsystem — three bug passes and three
performance passes — all consolidated into its two files. In `bugs-physics.txt`,
pass 3's findings are Section G, and Section H is the cell arrays. A fourth pass
(2026-12-12) checked every finding there against master and against the decompiled
client: seven were the client's own behaviour and moved to its Section D, and the
unbounded cell array turned out to be a different defect (Section H). In
`perf-physics.txt`, pass 2 (the coverage gap) is Section F and pass 3 (memory
layout and GC behaviour) is Section M.

**Measured deep dive (2026-11-25).** Physics and networking also have a pass in which
every cost was *measured* on the real Release build instead of reasoned:
- `perf-physics.txt` Section Q: PC.* for the per-frame update and collision driver,
  PG.* for geometry, cells, BSP and animation.
- `perf-network.txt` Section G: NT.* for the transport and session layer, NM.* for
  message construction and fan-out.

Each section has its own priority list and a corrections list. Earlier findings it
contradicts carry a `[Measured ...]` or `[Pass 6 ...]` pointer. Bugs found along the
way are in `bugs-physics.txt` Section Q and `bugs-network.txt` Section F. The
benchmark code is in [benchmarks/](benchmarks/README.md).

**Review of the measured deep dive (2026-11-25).** A second, independent pass checked
those two sections against the source and re-measured them on the real classes:
- `perf-physics.txt` Section R: the per-object tick loop measured (R.1), and real
  physics updates run end to end (R.4, run again on master on 2026-12-12).
- `perf-network.txt` Section H: Section G re-measured on the real session classes
  (H.A, H.B), the Linux send-cost finding (now in NT.2), and the inbound action path on
  the world thread (H.I, findings IN.*). Sections G and H were run again on master
  on 2026-12-12; the report's header says what the load tests show, and Section L
  what their heap dumps hold.

Where the review disagrees with the first pass, the finding carries a
`[Pass 7 ...]` or `[Review ...]` pointer, and R.C / H.B list the corrections. R.E and
H.E are the current priority lists. New bugs are in `bugs-network.txt` F.5-F.6 and
`bugs-worldobjects.txt` W.16-W.17.

A second review of Sections R and H re-ran their key measurements, and they reproduce.
R.V and H.V list what it changed:
- the R.1 active-list design missed several wake-up sources (those for creatures are
  in R.1 now);
- H.2 applies to hosts with 6+ vCPU;
- NT.3's ratio is 2-5x;
- `ReceiveFromAsync` is no better than an APM receive (NT.2).

It also corrects the fix for `bugs-worldobjects.txt` W.17. Findings it touched carry a
`[Second review ...]` pointer.

On 2026-12-13 NT.3 was built on the real session (upstream PR #4603, open). Its entry
has the measurements; [benchmarks/net-wire](benchmarks/README.md) is the rig that
compares what two builds send. What the rig showed of master's send path is in
`bugs-network.txt` F.7 and I.11-I.13.

The same day the stream and the writer that every message makes (NM.3) were built away
for the four frequent messages (upstream PR #4604, open). NM.3 has the measurements, and
[benchmarks/net-msg](benchmarks/README.md) is the rig that compares the messages two
builds make.

That night five small allocations of a moving object's physics were built away
(`perf-physics.txt` P.9, P.10, S.7 a-c, PC.6 and S.8; upstream PR #4605, open). S.6 has
the measurements, and [benchmarks/physics-alloc](benchmarks/README.md) is the rig that
compares how two builds move, chase, stick and turn.

On the 14th what is left of run 169's list was sized (`loadtest-plan.txt` C.26, "THE SAME
LIST SIZED"): ten small fixes, about 295 lines of code, sit on about 28 MB/s of the 134.8.
Two of them are counted from a build (`q28-small`); the others are estimates from reading
the code, and none is built. Each has its figures in its report: `perf-managers.txt` P.0b
(the landblock tick, with a model's measurements), `perf-worldobjects.txt` O.1, O.6, O.7,
O.9 and P.8, `perf-entity-server.txt` E.4, `perf-physics.txt` S.6.

**Measured on a live shard (2026-11-26).** Heap snapshots, counters and traces from
FrostfACE (~300 players online) are in `perf-managers.txt` Section G (P.14) and
`perf-database.txt` Section F (Q.13).

**Measured under load (2026-11-26/27).** Whole-server runs of the `/loadtest` command
(no players, 8 vCPU Linux VM) are in `perf-physics.txt` Section S:
- On a populated surface nearly every landblock ends up in one landblock group, so the
  "multi-threaded" tick runs on about one thread and the server manages 39 updates a
  second on 1.45 of 8 cores (S.1). A test build that ticks landblocks in 4 x 4 colour
  phases cut the world update by 42% (18.8 against 32.1 ms, 50 updates a second), with
  no cross-thread errors, in a load test without players. On the dungeon load the same
  build was 31% slower (8.0 against 6.1 ms): it hands out landblocks in arbitrary
  order, where master orders its groups heaviest first. Ordering each phase heaviest
  first (2026-11-29) brings that to +9% (6.7 ms) and keeps the surface gain.
- When memory gets tight, the GC stops the world for 1.3-4.3 s, and for up to 8 s when
  the compactions chain; one surface run had a 10.9 s world update (S.2).
- Gen2 carries 1-5.7 GB of free space on top of 6.5-7.5 GB of live objects (S.3).
- Each young collection pauses for ~25 ms, longer than a 60 Hz tick. Most of it is spent
  finding and moving objects that old objects point to, not on stacks. On the surface
  the GC often collects every 160 MB instead of every ~530 MB: with less than ~2.6 GB of
  RAM free, .NET trims the young-generation budget by memory load, unless its DATAS tuner
  last changed the budget itself (S.4).
- The fixes that these runs tested are in master (#4560, #4561, #4572 to #4577, #4583,
  #4587), and the findings have left the report. What each was worth under load is in
  [loadtest-plan.txt](loadtest-plan.txt), D.8 and D.11.

Bugs seen in those runs: `bugs-command.txt` X.14, `bugs-managers.txt` M.16 and M.17,
and `bugs-physics.txt` Q.5. The run plan, what each run tests and the results log are in
[loadtest-plan.txt](loadtest-plan.txt).

Runs 160 to 164 (8 December) are shutdowns with the players still in the world. They
measure the database queries on the world thread at every logout (`bugs-managers.txt`
M.19), confirm `bugs-worldobjects.txt` W.19 by injection, and show that a shutdown
waits for the database loads of logins it then refuses (M.20).

---

## Highest-value fixes

Severity-ordered, not effort-ordered.

1. **Exception isolation** in the world tick —
   `bugs-managers.txt` M.0a, `bugs-entity-server.txt` E.0d. An exception in a queued
   action, a database callback or an object's tick ends the process for everyone.
   The UDP receive thread and the client-message handlers are guarded.
   *Caveat, since this is the most-cited recommendation here:* catching is not
   free. An exception thrown mid-action leaves game state partially mutated — a
   half-completed transfer, a half-applied teleport — and log-and-continue keeps
   playing on it. It is still clearly the right call (the alternative loses all
   unsaved state for everyone), but choose the **granularity** deliberately:
   per-queued-action isolation contains damage far better than one try/catch
   around the whole tick, and the inbound-packet boundary should drop the packet
   rather than continue processing it.
   *One more entry point was later found and verified:* `bugs-factories.txt` G.0 —
   `CreateRandomLootObjects` has a `try/finally` whose `finally` body is entirely
   commented out and which has **no `catch`**, so any loot-generation throw escapes
   through `Creature_Death` into the landblock tick, where nothing catches it either
   (by reading, not run). That re-rates several loot findings from "empty corpse" to
   this item's outcome.
2. **Characters restored before `/restoreretailcharacter` skipped staff properties**
   — `bugs-command.txt` X.1. The command (on `combined` and `RetailCharacterImport`)
   skips them now. A character restored earlier from a retail staff character keeps
   map-click teleport, invincibility, portal and house-barrier bypass, free spell
   components and cloak. Not checked on any shard. Letting any player restore any
   retail character is by design.

**The open high findings, sized** on 2026-12-14 against master 11fb77938 (`combined` for
X.3): about 340 lines of code for all of them. These are estimates from reading the
code, none is built or tested, and each finding carries its own figure. The two
allocation fixes that were estimated the same day and then counted came out at about
twice the estimate, so read these as low.

| Report | Lines for each finding | Sum |
|---|---|---|
| managers, entity-server | M.0a with E.0d ~60, M.3 ~25, M.4 ~10, M.2 ~8; M.5 is not sized | ~103 |
| factories | G.6 ~22, G.1 ~20, G.5 ~20, F.1 ~15, G.4 ~8, G.0 ~6 | ~91 |
| database | D.2 ~35, D.3 ~20 (without the unique index) | ~55 |
| datloader | A.1–A.6 and A.8 | ~45 |
| common | C.1 ~20 and ~30 of test, C.2 ~10 | ~30 |
| adapter | A.5 8–16 | ~12 |
| command | X.3 ~5; X.1 is a database check, no code | ~5 |

The smallest fix for the worst outcome is G.0 (6 lines). Its catch keeps G.1, G.4, G.5
and the cantrip-rate case (F.0a, low) inside loot generation on the corpse, generator
and wielded-treasure paths.

**Nine of the smallest were checked on 2026-12-14** against the world database (base
v0.8.7, patch v0.9.287), the decompiled client and the callers. One is still high:

| Finding | Outcome |
|---|---|
| `bugs-managers.txt` M.5 | Still high. The one-line fix would cut real content short: it nests 79 sets deep. Not sized until the stack is measured |
| `bugs-managers.txt` M.1 | Not a bug: online and offline players get the same state (now D.10) |
| `bugs-factories.txt` G.2 | Not a bug: every stock gem and dinnerware weenie has the value filter |
| `bugs-entity-shared.txt` S.3 | Not a bug: the read lock stays, on the user's word (now I.12) |
| `bugs-factories.txt` F.0a | Low: it takes an admin who sets a cantrip level rate to 0. The fix first filed did not work |
| `bugs-factories.txt` G.3 | Low: cannot happen with the stock data |
| `bugs-factories.txt` G.7 | Low: no caller passes a code out of range |
| `bugs-worldobjects.txt` W.2 | Low: the retail client cannot send the message |
| `bugs-adapter.txt` A.1 | Low: nothing in the repository calls the method |

F.0a, G.7 and A.1 were built with tests and then dropped by the user as too minor or too
rare for a PR, and G.3 and W.2 before them. Checks against malformed client messages
belong in the message handlers of the networking code, not in game code (the user's
decision, on W.2).

**Largest performance finding** (separate from the list above): `perf-entity-shared.txt`
E.1 — every Biota property read takes a `ReaderWriterLockSlim`, roughly 10-15x the
cost of the dictionary lookup it guards. A single player-vs-player melee swing costs
~150-220 lock acquisitions. The `[Ephemeral]` fast path does not mitigate it: I
verified only **9 of 404** `PropertyInt` members carry the attribute, and none of the
combat properties do. Plausibly outweighs everything in the other eleven performance
reports combined — and carries the largest blast radius, so measure first.

**The two *process-wide* locks in physics are no longer leads.**
`LandblockManager.GetLandblock` returns a loaded landblock without its lock since
#4575. `ObjectMaint.rwLock` is still `static`, and making it per-instance would
deadlock (see the resolved-assumptions note below), but its hot reads take no lock
since #4573, and the load test with 500 clients has no lock wait left to take
(`perf-physics.txt` F.1). What is left in the physics tick's own loop is a call for
every creature 60 times a second (R.1).

**Largest memory finding** (measured on a live shard): `perf-managers.txt` P.14.
`PlayerManager` keeps the full biota of every character, online or not, for the life
of the process. On FrostfACE (32,840 characters, nearly all knowing ~4,000 spells) the
spellbooks alone are 2.49 GB, 40% of a 6.2 GB live heap. The figure is the same at 2
hours and at 69 hours, so it is a fixed startup cost, not a leak. Online players'
cached EF contexts hold the same spells again as tracked rows, ~0.3 GB more
(`perf-database.txt` Q.13). The spellbook arrays hold no object references, so they
are unlikely to lengthen young-GC pauses.

**On physics heap pressure specifically:** `perf-physics.txt` Section M: there is **one
`struct` in the 164-file physics subsystem**, `AFrame`, since #4561. Every other value
type — `Sphere` (16B payload), `Position` (48B) — is a heap-allocated class, because
the C++ port turned stack values into references wholesale. Master pools the transition
and reuses its spheres, so an update on flat ground allocates 128 B (R.4). Section M.12
is the practical part: it
separates cheap Gen0 churn, which should be attacked structurally rather than one
allocation at a time, from the genuinely *promoted* allocations (M.1 visibility
lists, M.9 `LinkedList` nodes) that are worth fixing
individually. Note that `Position`'s reference semantics also *caused* a real bug —
`bugs-physics.txt` G.14 — so a struct conversion would eliminate that class of
defect, not just its symptom.

---

## Design notes

| Report | Question | Verdict |
|---|---|---|
| [design-socket-listener-modernisation.txt](design-socket-listener-modernisation.txt) | Modernise the UDP listener — use System.IO.Pipelines? | **Not Pipelines** (wrong tool for datagrams), and not an async receive either: the listener is one blocking thread per port (#4600). Left: the `IPEndPoint` per datagram and `Span` parsing |
| [design-mod-system.txt](design-mod-system.txt) | Review the mod (plugin) system: bugs, modern standard, cost with no mods | **No cost when idle**; lifecycle bugs MOD.1-16 (hot reload, `/mod find`, command override); move from Harmony-only to explicit extension points |

## Executed tests

| Report | What was run | Outcome |
|---|---|---|
| [roundtrip-adapter-tests.txt](roundtrip-adapter-tests.txt) | Round-trip tests over all 6 round-trippable `ACE.Adapter` conversion pairs, on .NET 10 (`Source/ACE.Adapter.Tests`) | All 23 tests pass; no open defects. Gaps: real content corpus, the GDLE JSON layer, the one-way converters |
| [loadtest-plan.txt](loadtest-plan.txt) | Whole-server `/loadtest` runs on an 8 vCPU Linux VM: baselines, A/B tests of physics and scheduling changes, heap and GC diagnosis | Running; results log updated after each run |

Unlike the audit reports, that document records **observed program output**, not
analysis. The result worth pulling out:

- **Every failure in this subsystem is silent.** Each converter ends in
  `catch { return false; }` with no logging, so a failed conversion reports only
  `false`, with no record of which field or record caused it. Finding any of this
  required an `AppDomain.FirstChanceException` handler to observe exceptions the
  converters swallow. That silence, not any single defect, is the most important
  finding in the document.

## Investigated issues

| Report | Symptom | Status |
|---|---|---|
| [issue-duplicate-allegiance-biotas.txt](issue-duplicate-allegiance-biotas.txt) | Duplicate allegiance biotas saved when a new allegiance is created | **Root cause identified** |

These are root-cause analyses of *observed* symptoms, so they carry stronger
evidence than the audit reports — the failure is known to occur, and the analysis
only has to explain it. The allegiance one traces to a check-then-act where the
existence check runs synchronously against the database while the create is
*queued* onto the serialized worker — so the check can run before the write it is
meant to observe. **It does not require two threads**, which is why it is
intermittent.

## If your goal is CPU / allocation / GC reduction

For physics and networking, start with the *measured* priority lists:
- `perf-physics.txt` R.E (which revises Q.E)
- `perf-network.txt` H.E (which revises G.E)

They supersede the reasoned rankings where the two disagree. Otherwise, start with
**[cpu-gc-plan.txt](cpu-gc-plan.txt)** — a cross-cutting execution plan
that pulls the CPU and allocation items out of all 12 performance reports and orders
them by *(expected win × confidence) / risk* rather than by subsystem. It is tiered:

- **Tier 1** — 14 local, low-risk items, several already verified. Safe to apply
  without measurement, and they reduce noise for everything after.
- **Measure** — establish a baseline before Tier 2. This is now the binding
  constraint, not the accuracy of the analysis.
- **Tier 2 / Tier 3** — the larger wins, but Tier 3 contains *every retraction in
  this doc set*. Establish the invariant before touching those.

The section below gives the GC **cost model** the plan's ordering rests on; the
per-subsystem `perf-*.txt` reports give the detail.

## Where to reduce GC pressure

This cuts across six reports, so it lives here rather than in any one of them.

**The ranking is not by allocation volume, and that is the whole point.** A Gen0
collection costs roughly proportional to **survivors**, not to garbage — bump-pointer
allocate, copy out the few survivors, reset. Short-lived Gen0 garbage is close to
free. What actually costs is anything that *survives*: it gets copied into Gen1, then
Gen2, and Gen2 collections are what stall you. So "where are the most allocations" is
the wrong question; "what survives" is the right one, and it inverts the obvious
ordering.

### Tier 1 — Retention. Fix first, because it is not garbage at all.

- **`bugs-physics.txt` Section H — retracted.** This entry used to say that
  `CellArray.Cells` grows without bound and that its `ElementAt` loops are why the
  server degrades with uptime. The measurement does not support that: a walking
  creature's own cell array stays empty, and the transition's is cleared at every reset
  since #4561. What grew was `ShadowObjects`, which is cleared since #4599.
- **`perf-network.txt` P.8** — `cachedPackets` retains every sent packet for 120
  seconds: roughly 1 MB per session, so ~200 MB at 200 players, all promoted to Gen2 —
  when the NAK window (`MaxNumNakSeqIds`) is only 115 packets. Cap by count, not just
  by age. *(That is a client that never acknowledges. In the load tests' heap dumps a
  session holds 17-32 cached packets, 5-19 MB in all at 500 and at 1,000 clients:
  `perf-network.txt` L.2.)*

### Tier 2 — Promotion. Allocations that live long enough to be copied.

- **`perf-physics.txt` M.1** — visibility lists. `GetServerObjects` copies the whole
  landblock plus 8 adjacents, then `.Where().ToList()`: two lists of hundreds of
  references **per cell transition** on the outdoor path — large enough and live long
  enough to survive a Gen0 collection under load. The clearest promotion path in
  physics; the fix is a list that each thread keeps, as the dungeon path has since
  #4587. *(Frequency corrected: an earlier draft said "per tick" — verified to be
  per cell-transition, roughly an order of magnitude rarer. Still Tier 2, but do not
  expect 60Hz-scale returns.)*
- **`perf-physics.txt` M.9** — `LinkedListNode` allocations hanging off long-lived
  `MotionState`. Nodes churned during sustained combat are prime Gen1 candidates.
- **Broadcast recipient lists** — `ObjectMaint.GetKnownPlayersValuesAsPlayer`. Found
  **independently by three audits** (`perf-network.txt` P.9, `perf-entity-server.txt`
  E.3, `perf-physics.txt` F.2), which is good evidence it is real. O(P²) per landblock
  per second in crowds. Fix once in `ObjectMaint` and all three benefit.

### Tier 3 — Volume. Highest raw rate, but attack it structurally.

- **`perf-network.txt` P.2** is the largest single allocation *rate* found anywhere in
  the audit: `CreateServerFragment` does a full `byte[]` payload copy **per
  recipient** — estimated ~600k `byte[68]`/sec at 100 mutually-visible players, order
  40 MB/sec. It is pure Gen0, so cheap per byte. The measured pass found that rate
  ~12-60x too high for players, and `NT.3` (serialise each packet once) is the fix:
  built, upstream PR #4603, open since 2026-12-13.
- **`perf-physics.txt` R.4** — what is left of the physics per-update churn, measured on
  master: 128 B per update on flat ground, a `Sphere` copy in `LandCell.FindEnvCollisions`
  (F.11) and a `ShadowObj` (P.4) for each transition.
- **`perf-physics.txt` S.6** — where physics allocates with 1,000 clients (run 169):
  35.9 MB/s, 27% of the server's bytes, site by site. Five small changes sit on about
  9 MB/s of it: built, upstream PR #4605, open since 2026-12-13 (with 100 clients the
  five sites fall from 3.3 MB/s to 0.8). S.7 and S.8 are the two sites that had no finding
  (target tracking, collision reports), and S.9 judges the newer .NET features against
  that load. The same trace for networking is in `perf-network.txt` under UNDER LOAD.

### One multiplier that applies to all of it

Allocation on **landblock worker threads** costs more than the same allocation
elsewhere, because a GC pause there stalls the parallel physics tick for every player
in that group. That is why loot generation matters despite being bursty
(`perf-factories.txt` Section H closing note), and it is an argument for prioritising
physics and loot allocations over equally-sized ones on cold paths.
*[Measured under load, `perf-physics.txt` S.4-S.5: a collection stops every thread at
once, wherever the allocation that triggered it ran. What a megabyte costs depends on
the total allocation rate, not on the thread. Loot and physics still matter for their
volume.]*

### Confirm before committing effort

Under the load test (`perf-physics.txt` S.2-S.4, no players) Server GC is on with 8
heaps, and each young collection stops the world for ~25 ms. Volume does cost: one
stop per ~530 MB allocated (every 160 MB when free memory is low, S.4). With less
allocation DATAS drops to fewer heaps, and each stop gets longer (S.4).
The rest is not yet profiled.
`dotnet-counters` on `gen-0/1/2-gc-count` and `alloc-rate`
under a populated load settles the ranking above — specifically **whether
promotion is actually occurring**, which is the premise for putting Tier 1 and 2 ahead
of Tier 3. Also check `GCSettings.IsServerGC`, since Gen1 cost differs sharply between
configurations. What survives a collection with 500 clients was measured since:
`loadtest-plan.txt` D.22.

---

## How to read these reports

**Confidence varies, and is stated per finding.** Every report opens with a
verification block. Findings marked **VERIFIED DIRECTLY** were read line by line
and confirmed; two physics trajectory findings were **VERIFIED EMPIRICALLY** by
running 200,000 random shots (run again on 2026-12-12: the NaN is real, the projectile
leak first reported is not), and `bugs-physics.txt` and `bugs-network.txt` say for
each finding whether it was run, compared with the client or only read (pass of
2026-12-12). Everything else came from a subagent audit with a
traced, concrete failure scenario but no independent re-verification — spot-check
before writing a fix.

This matters concretely. Two hypotheses I carried into audits turned out to be
**wrong** (off-by-one RNG in Factories; per-roll table rebuilds), and one subagent
claim was **false** — that `PlayerManager.GetAllOffline()` returns `null`, which it
does not. All three are recorded as non-findings or corrections rather than quietly
dropped, because each would otherwise have misled someone.

A check of nine small high findings on 2026-12-14 left one of them high (the table under
Highest-value fixes). Three were not bugs, and two fixes as written were wrong. For a
finding that depends on world content or on what a client can send, query the world
database or read the client before rating it.

**External calibration.** Where findings from this doc set have been independently
acted on upstream, the fixes matched the recommendations essentially verbatim — but
read that narrowly, because it lands exactly where the pattern below predicts: those
were **pure local-dataflow defects**, of the shape "a wrong collection named two
lines from the right one". None required reasoning about threading, lifetimes, or
cross-subsystem coupling.

This is the same split that shows up in the retractions above: **claims about local
dataflow have held; claims about system-level coupling have not.** So the four
confirmations should raise your confidence in findings of that shape specifically —
"this line contradicts the two beside it" — and should *not* transfer to the
`[Ephemeral]`, lock-topology, or cache-invalidation recommendations, which is where
every error in this doc set has occurred.

**One entry recommended a fix that would have broken gameplay**, and it is worth
singling out because it is a different and worse failure mode than a factual error.
`perf-worldobjects.txt` Q.13 originally proposed marking `TimeToRot`,
`RegenerationTimestamp` and `GeneratorUpdateTimestamp` as `[Ephemeral]` to stop
per-heartbeat database writes — and rated it "provably safe". But `[Ephemeral]` means
*does not need to be restored after a restart*, and `TimeToRot` is remaining rot time:
making it ephemeral would reset every corpse's decay countdown on every restart, so on
a frequently-restarted shard items would never decay. `RegenerationTimestamp` is
load-bearing too, via a single `== 0` test that distinguishes a fresh generator from
one that has already run. The entry now carries the retraction, the per-property
analysis, and the only real lever (write *cadence*, with an explicit
data-loss-on-crash tradeoff). **The generalisable lesson, which applies across this
whole doc set: "written often, rarely read" is not grounds to stop persisting a value
— check what depends on it across a restart first.**

**Coverage is not exhaustive.** An independent upstream fix pass merged in
November 2026 corrected several defects in Command, WorldObjects and DatLoader
that none of these reports had flagged — among them discarded method results and
an inverted boolean, two patterns the reports hunt elsewhere. Treat each report as
a verified sample of what is there, not an inventory of everything.

**Four recommendation patterns in this doc set carry assumption risk.** After the
Q.13 error above, I audited every report for the same shape — proposing to drop,
cache or delete something without checking what depends on it. Findings are
generally safer than *recommendations*, because a finding describes code that exists
and a recommendation predicts a change is safe. Treat these four categories with
extra scrutiny:

1. **"Delete it, there are no callers."** ACE ships a **Harmony-based mod system**
   (`ACE.Server/Mods/`) that loads arbitrary assemblies from disk at runtime
   (`ModContainer.cs:33-41, 202`). Mods can reference any public API, and Harmony
   patches methods at runtime — so "no callers in this solution" does **not** mean
   "no consumers" for anything `public`. Corrected in `perf-physics.txt`
   (`MotionTable` speed dictionaries) and `bugs-physics.txt` (`Command/`): prefer
   `[Obsolete]` or a file-level comment over deletion. *Deleting an unreachable
   branch inside a method is unaffected and remains safe* — that is most of the
   "dead code" entries.
2. **"Cache it, the data is immutable."** Verified false as a generalisation here.
   `bugs-datloader.txt` D.6 documents `Texture.GetBitmap` mutating a **cached**
   `Palette` in place. An earlier `perf-datloader.txt` finding asserted `CellStruct`
   geometry was "immutable and safely shareable" — it has all-public mutable fields
   and no `readonly`. The audit was done before master shared the geometry (#4560): no
   writes in-tree (`perf-physics.txt` Q.C). The rule stands: audit every consumer for
   writes before sharing instances, or a per-cell allocation becomes cross-cell
   corruption.
3. **"Cache it at equip time, it's static per item."** `perf-worldobjects.txt` Q.6
   proposed caching armour level and resistances at equip time while parenthetically
   noting "unless tinkered" — but a player can tinker an item *while wearing it*, so
   an equip-time snapshot goes stale immediately. Now flagged: enumerate every
   mutation source (tinker, imbue, admin command, post-creation mutation) or use a
   version stamp rather than a snapshot.
4. **"Reuse a scratch buffer / pool the object."** Safe only if the object never
   escapes. This one was mostly handled correctly in-line — the transition pool had
   a verified escape hazard (`transition()` returns its object to callers outside
   physics; #4561 releases it only at the internal owner scopes), and
   `perf-physics.txt` M.1 carries a "confirm no caller retains the list" caveat — but
   apply the same check to any new pooling.

**Both previously-flagged assumptions have now been resolved by direct verification,
and both were wrong** — one seriously:

- **`ObjectMaint.rwLock` must stay static.** The proposal to make it per-instance
  would **deadlock the server**. There are twelve cross-instance calls inside
  `ObjectMaint.cs` of the form `obj.ObjMaint.<Method>(PhysicsObj)`, maintaining
  visibility "for both parties" — and they are made *while holding the lock*
  (`AddKnownObject`, from line 279). With one static lock declared
  `SupportsRecursion` that is safe same-thread re-entry; with per-instance locks it
  is a textbook lock inversion, triggered by two players simply entering each other's
  visibility range on different worker threads. The static lock is **load-bearing,
  not an oversight**. Lock-free reads of the hot tables are in master (#4573). Beyond
  that the fix must be hoisting the paired writes out of the lock, or a total lock
  order — not changing the field modifier. Corrected in `perf-physics.txt` F.1, which was
  previously and wrongly labelled "the single best change in this document".
- **The `ObjDesc` invalidation list was incomplete.** Reading both
  `CalculateObjDesc` implementations shows it depends on `ClothingBase`,
  `HeadObjectDID`, `PaletteTemplate`, `SetupTableId` and `Shade`, plus — for
  creatures — `EquippedObjects` and each equipped item's `TopLayerPriority` and
  `VisualClothingPriority`. So equip/dye/cloak/barber misses **(a)** visual-property
  changes on a *worn item*, which must propagate to the wearer, and **(b)**
  `SetupTableId` changes, i.e. `@morph` and every transform — under which a morphed
  creature would keep rendering its old model to every observer. Corrected in
  `perf-worldobjects.txt` P.2, which now recommends a version stamp over an
  enumerated hook list, precisely because enumerating is what failed here.

**A full sweep of the remaining recommendations was then done, and it found one more
of the same kind plus two that need re-framing.** The results are worth stating
because they show *which* kinds of recommendation failed:

- **`perf-physics.txt` O.5 — retracted fix.** It advised "honour the existing
  `CellArrayValid` flag and skip the cell rebuild." Verified: `CellArrayValid` is
  assigned in **eleven** places and **never read anywhere** — write-only dead state,
  the same shape as the `NumCells` counter (`bugs-physics.txt` Section H). Its
  set/clear discipline
  has therefore never been exercised, so there is no evidence it is correct, and
  honouring it could silently skip a required rebuild. Now recommends deriving the
  skip condition directly instead. **An existing mechanism being present is not
  evidence it is correct** — that is the third time that exact assumption has failed
  here (`ObjDesc` invalidation, `CellArrayValid`, and the `[Ephemeral]` attribute).
- **`perf-physics.txt` O.1 — re-framed.** Collapsing the quadratic insertion nesting
  also reduces the *number of collision-resolution attempts*, so it can change
  movement outcomes in tight geometry. Valid and worthwhile, but it is a behaviour
  change to be validated against walking into corners and up stairs — not a free
  refactor.
- **Exception isolation — caveated**, see the note under fix #2 above.

**What held up:** the "zero-risk" claims that were pure *local dataflow* — redundant
calls and dead reads, where the surrounding methods were verified side-effect-free.
**What failed:** every
claim about *system-level coupling* — locking, persistence, cache invalidation. That
is the useful split. Treat a recommendation as reliable in proportion to how local its
reasoning is.

**the recommendations in this doc set are less reliable than the findings**, and the
ones that sound most confident deserve the most scrutiny. Three of the entries
originally labelled "the single best change in this document" have now been retracted
or re-framed.

**No performance report is profiled.** All of it is reasoned from reading call paths
and weighting by call frequency. The codebase ships instrumentation —
`ServerPerformanceMonitor`, `RateMonitor` — and those counters should be the
baseline before and after any change. Note `Config.js:51` on this checkout sets
`ServerPerformanceMonitorAutoStart: true` while the shipped `.example` default is
`false`, so that instrumentation's own overhead is live here.

**"Investigated, not a bug" sections are deliberate.** Every report has one. They
record patterns that look wrong but are intentional, with the reason — `Chest.Close`
apparent infinite recursion (C# member lookup excludes the overridden base), the
`ElementAt` grow-during-iteration in physics (a snapshot would drop transit cells),
`ThreadSafeRandom`'s inclusive bounds. They exist so later passes don't re-burn
effort.

**Coverage is not saturated — and this is now measured, not assumed.** Physics had
three bug passes, and *each found more than the last*: 5, then 10, then 14. Pass 3
found the most because it was aimed deliberately at ~7,900 lines the earlier passes
never read. That is not the code getting worse; it is evidence that breadth-first
sampling of a large hand-ported subsystem does not converge quickly. **Every other
subsystem has had exactly one pass**, so read each report as a lower bound.

**The most productive lens on ported code is the porting artifact.** Physics is a
hand-port of the original C++ client engine, and nearly every high-severity finding
in it is a C idiom whose semantics silently changed in translation: a C array plus
count becoming a .NET collection whose count no longer clears it; C value semantics
becoming C# reference aliasing; `ref` applied to a struct *parameter copy* so the
result is discarded; unset `out` params defaulting to `NaN`; a decompiled `goto`
graph with every branch left commented out. Leading with that lens found far more
than generic bug patterns did.

**Severity is scoped to reachability.** `bugs-datloader.txt` describes ~170 parsers
trusting file-supplied lengths. That reads alarmingly in isolation, but dat files
are operator-supplied and parsed at startup from local disk — not a remote attack
surface. Contrast `bugs-network.txt`, where the same *class* of defect is reachable
by unauthenticated remote input. Don't quote either without its reachability context.

---

## Cross-cutting themes

Worth knowing before picking up individual fixes.

**Non-atomic transfers.** Nine of thirteen WorldObjects findings share one shape:
remove from source, add to destination unchecked, no rollback. The correct pattern
exists in-tree in exactly one place (`Player_Inventory.cs:3350-3377`). A single
checked-transfer helper would close the whole class.

**Unvalidated counts as allocation sizes or loop bounds.** Dominates
`bugs-datloader.txt`, and appears in `bugs-network.txt` (remote) and
`bugs-database.txt`. In DatLoader one change to `UnpackableExtensions.cs` hardens
~40 of 51 parsers at once.

**Guards that don't match what the code reads.** Where one branch guards correctly
and an adjacent branch doesn't, it's a copy-paste slip, not intent — confirmed
repeatedly across `bugs-command.txt` and `bugs-managers.txt`.

**Fixes that resolve a bug and a performance problem together.** DatLoader's
`streamMutex` and block walk, and `UnpackableExtensions`. Sequence
these together rather than fixing each twice.

**One bug that looked like an accidental optimization is the client's behaviour.**
`bugs-physics.txt` G.13 — `AFrame.Equals` compares a value against itself, so pure
rotation reads as "unchanged" and skips `transition()` entirely. The client's own
update compares only the origins at that point, so it skips the transition for a pure
rotation too (checked 2026-12-12). Fixing `Equals` alone would route every turning
creature through the full collision path, which the client does not do: change the
caller to an origin comparison in the same change. Full note in `perf-physics.txt`,
pass 2, Section E.

**Work proportional to content rather than activity.** The landblock tick, broadcast
recipient lists, and physics cell tracking all scale with total objects rather than
active ones. The codebase already solved this correctly once — the sorted next-tick
lists in `Landblock` — and the same principle applies elsewhere.

---

## Suggested next steps

1. Exception isolation — three unguarded entry points (M.0a, E.0d, G.0), re-checked
   on master 2026-12-14.
2. Check the characters that `/restoreretailcharacter` restored before it skipped
   staff properties (`bugs-command.txt` X.1).
3. Spot-verify any finding before acting on it.
4. Profile against `ServerPerformanceMonitor` before acting on any perf report.
5. Consider another physics pass. Both remaining gaps are named in
   `bugs-physics.txt` Section F: `Common/` (7,677 lines, untouched by pass 3) then
   `MotionTable.cs` against the original client's `CMotionTable` semantics. Compare
   each candidate with the decompiled client before filing it: seven findings of the
   first three passes were the client's own code.
6. Extend the `ACE.Adapter` round-trip tests to a real content corpus, the JSON
   layer for the GDLE pairs and the one-way converters
   (`roundtrip-adapter-tests.txt` section 6).
