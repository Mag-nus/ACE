# ACE.Networking migration plan

For an agent working in `../ACE` (the `Mag-nus/ACE` fork). Three PRs, one per phase. Each PR gets its own branch based on `origin/master`. Follow `../CLAUDE.md`: git rules, line endings, no worktrees on the share. The user pushes and opens the PRs.

**Goal:** a network library, `Source/ACE.Networking`, in ACE. ACE.Server uses it, and later it also supports the client role for Mag-ACClient. The library's design and the retail client's wire behavior are in [ACE.Networking.md](ACE.Networking.md).

**Baseline** (scratch copy of `origin/master` `055a66c6a`, 2026-11-29; re-check it, master may have moved):

- `ACE.sln` builds with 16 warnings.
- `ACE.Server.Tests`: 47 pass and 4 fail without a database or config: `CanParseStarterGearJson`, `CommandManager_Initialize`, `DatabaseManager_Initialize`, `WorldManager_Initialize`.

## Phase 1: create the library and move files

**Done** on ACE branch `ace.networking-phase-1` (`b6cb11bca`), not yet merged into `origin/master`, and copied into this repo. It differs from the plan below:

- The namespaces are already `ACE.Networking.Common.*`.
- The files are under `ACE.Networking/Common/`, leaving room for `Client/` and `Server/` folders.
- `MessageBuffer`, `MessageFragment` and `NetworkBundle` are public, and `Packet.Data` has a public setter, instead of using `InternalsVisibleTo`.

A pure move: no bug fixes, renames, namespace changes or behavior changes. A trial of exactly this phase on a scratch copy built the whole solution with the same warnings and the same test results as the baseline.

**Rules**

- `git mv` each file and leave its content alone, apart from the one edit below.
- Namespaces stay `ACE.Server.Network.*`. That way every `using` in ACE.Server stays valid, and so does every lookup by full type name: logger names (log configs filter on `ACE.Server.Network`), reflection, Harmony. ACE's `.editorconfig` sets `dotnet_style_namespace_match_folder = false`.
- The library mirrors `ACE.Server/Network/`'s folders, so a file's folder still matches its namespace suffix. These are the files' final places: phase 2 renames files in place, and phase 3 adds a `Client/` folder.

**Files to move** (39), from `ACE.Server/Network/` to `ACE.Networking/`, same relative paths:

| Folder | Files |
|---|---|
| (root) | `ClientMessage`, `ClientPacket`, `ClientPacketFragment`, `Extensions`, `GameMessageGroup`, `MessageBuffer`, `MessageFragment`, `NetworkBundle`, `NetworkStatistics`, `Packet`, `PacketDirection`, `PacketFragment`, `PacketFragmentHeader`, `PacketHeader`, `PacketHeaderFlags`, `PacketHeaderFlagsUtil`, `PacketHeaderOptional`, `ServerPacket`, `ServerPacketFragment`, `SessionConnectionData` |
| `Enum/` | `NetAuthType` |
| `GameAction/` | `GameActionType` |
| `GameEvent/` | `GameEventType` |
| `GameMessages/` | `GameMessage`, `GameMessageOpcode` |
| `Packets/` | all 7: `PacketInboundConnectResponse`, `PacketInboundLoginRequest`, `PacketInboundWorldLoginRequest`, `PacketOutboundReferral`, `PacketOutboundServerSwitch`, `PacketRejectRetransmit`, `PacketoutboundConnectRequest` |
| `Sequence/` | all 7: `ByteSequence`, `ISequence`, `SequenceManager`, `SequenceType`, `UIntSequence`, `ULongSequence`, `UShortSequence` |

**What stays in ACE.Server, and why**

- `NetworkSession`, `Session`, `ConnectionListener`, `SessionTerminationDetails`, `ChatPacket`, `Managers/`, `Handlers/`: they depend on server types. Phase 2 decouples `NetworkSession` and moves it.
- Message-level and game-level code: `GameMessages/Messages/`, `GameEvent/Events/`, `GameAction/Actions/`, `GameEventMessage`, `GameActionPacket`, the `GameMessage` and `GameAction` attributes, `Motion/`, `Structure/`, and the other 15 files in `Enum/`.
  - Some of these compile on their own, but they're the server's message writers and handlers, not transport.
  - Handler discovery (`InboundMessageManager` scanning `Assembly.GetExecutingAssembly()` for the attributes) still finds every handler, because none of them move.

**The one edit:** delete line 1 of `NetworkStatistics.cs`, `using ACE.Server.WorldObjects;`. Nothing in the file uses it, but it names a server namespace, so the file won't compile in the library. Without this edit, `NetworkStatistics`, `ClientPacket` and the three inbound handshake packets would have to stay behind.

**Project and build files**

- **`ACE.Networking/ACE.Networking.csproj`:**
  - Copy `ACE.Entity.csproj`: net10.0, LangVersion 14, AnyCPU, the same metadata and the same `LICENSE` pack item.
  - Set its own `Description`.
  - Reference `ACE.Common` and `ACE.Entity`.
  - Add `<InternalsVisibleTo Include="ACE.Server" />`. `NetworkSession` uses the internal `MessageBuffer` and `NetworkBundle`; the trial build fails without it. Drop it in phase 2 if nothing in ACE.Server still needs it.
- **`ACE.Server.csproj`:** add a `ProjectReference` to ACE.Networking.
- **`ACE.sln`:** add the project by hand, copying ACE.Entity's entries: project type GUID `{9A19103F-16F7-4668-BE54-9A1E7A4F7556}`, with `Debug|x64` and `Release|x64` mapped to `Any CPU`. Don't use `dotnet sln add`. It adds `Any CPU` and `x86` solution platforms, remaps every project and adds a BOM.
- **`Dockerfile`:** add `COPY ./Source/ACE.Networking/*.csproj ./ACE.Networking/` next to the other `COPY` lines, or `dotnet restore` misses the project. Nothing else lists projects: AppVeyor builds `ACE.sln`, and `.github/` only builds the Dockerfile.

**Decision for the user before PR 1: compiled mods.**
- A mod built against the current `ACE.Server.dll` that uses a moved public type, such as `GameMessage` or `GameMessageOpcode`, refers to it as a type in `ACE.Server`. After the move it will probably fail to load that type until the mod is rebuilt. This hasn't been tested.
- ACE.Server can keep such mods working with `[assembly: TypeForwardedTo(typeof(...))]` for each of the 36 public types moved. That adds one new file and changes none of the moved code.

**Verify**

- The whole solution builds with no new warnings.
- `ACE.Server.Tests` gives the same results as the baseline.
- `git diff -M --stat origin/master` shows 38 renames at 100% similarity, plus `NetworkStatistics.cs` renamed with one line deleted.
- On Windows (the VM can't run the game client): start the server, log in with a client, enter the world, chat, log out.

## Phase 2: renames and abstractions

ACE.Server's behavior and its bytes on the wire stay the same. Start by adding characterization tests against the phase 1 code:
- packet pack and unpack;
- checksums;
- fragmenting and bundling;
- `NetworkSession` send and receive through a fake transport.

They must pass unchanged at the end.

1. **Namespaces:** done in phase 1 (`ACE.Networking.Common.*`). Logger names changed with them, so server admins' own log configs that name `ACE.Server.Network` need updating. Say so in the PR.
2. **Role-neutral names**, from the Adapt table in [ACE.Networking.md](ACE.Networking.md#adapt):
   - `ClientPacket` → `InboundPacket` and `ServerPacket` → `OutboundPacket`, with their fragments; `ClientMessage` → `InboundMessage`.
   - `SessionConnectionData` → `ConnectionData`, with the ciphers named by direction: `CryptoClient` verifies inbound packets and `IssacServer` signs outbound ones.
   - The handshake packets drop `Inbound`/`Outbound` from their names, e.g. `PacketInboundLoginRequest` → `PacketLoginRequest`.
3. **`NetworkSession` → `NetworkConnection`, moved into the library.**
   - Today it references `session` about 70 times:
     - mostly `LoggingIdentifier`;
     - also `Player`, `Account`, `State`, `Terminate`, the endpoints, `logOffRequestTime` and `LogOffPlayer`.
   - It also calls `WorldManager`, `AuthenticationHandler`, `InboundMessageManager`, `NetworkManager.DefaultSessionTimeout`, `ConnectionListener` and `Timers.PortalYearTicks`.
   - Replace these with things the owner supplies:
     - events or an owner interface: message received, terminate, state;
     - an injected sender;
     - an injected clock;
     - a log tag;
     - timeouts passed in.
   - `Session` wires them up. Move the `Session*` enums it needs along with it.
   - Keep today's timers and send rules as the server role's settings; phase 3 adds the client's.
4. **Leave phase 3 alone:** don't change `PacketHeaderOptional`'s parsing, the timers or the send rules here.

**Verify:** everything from phase 1, plus the characterization tests.

## Phase 3: client role

**Started in Mag-ACClient.** The client code and its tests are being written there, in `Source/ACE.Networking/Client/` and `Source/ACE.Networking.Tests/`, and are to be carried into ACE for this PR. See [Client code](ACE.Networking.md#client-code) for what exists. It takes a different route from the steps below: it leaves `Common/` untouched and has its own packet reader and writer, so steps 1 to 4 describe what it does, not changes to make to ACE's classes.

This adds client support without changing server behavior. What the client sends, when and in what format comes from the retail client, not from ACE's server code:
- [ACE.Networking.md](ACE.Networking.md): the optional-header table, "Retail client behavior", and the idle cadence.
- `../acclient-AI-RE`.
- Retail captures in `../resources/Logs Unpacked/`, which `../Mag-ACClient/tools/acpcap.py` summarizes.

Cite the retail source in a short comment: `// retail: ClientNet::LogonUseTime`.

1. **`PacketHeaderOptional`:** read and write every field in the table. Today it reads only the fields clients send.
2. **Handshake packets:**
   - writers for the client-sent ones: LoginRequest, ConnectResponse, WorldLoginRequest;
   - readers for the server-sent ones: ConnectRequest, Referral, ServerSwitch, RejectRetransmit.
3. **`ConnectionData`, client role:** the seeds and cookie come from ConnectRequest, with the seeds swapped.
4. **`NetworkConnection`, client role:**
   - retail's checksum and sequence-number rules;
   - the header fields;
   - the timers;
   - `0x8000` at logoff, and `0x200000` only as a reply;
   - the 140 s timeout;
   - client fragment IDs.
5. **Client UDP transport:**
   - One socket. It sends to P, with ConnectResponse and CICMD going to P + 1.
   - It accepts replies from both P and P + 1; retail servers reply from P + 1.
6. **Login:** resend LoginRequest every 2 s, up to 20 times. Resend ConnectResponse every 0.333 s until connected.

**Verify**

- **Captures:** ConnectRequest carries both seeds in the clear, so a whole retail session tests every checksum, plain and encrypted. Parse every packet, then re-pack it and compare the bytes.
- **Loopback:** the client role against the server role.
- **Live:** log in to a local ACE server and receive the character list.
- **Wire check:** capture the client's traffic and compare its flags and cadence with a retail capture using `acpcap.py`.

## Not part of these PRs

- **Fixes from [ACE-ISSUES.md](ACE-ISSUES.md):** each is its own PR, following that doc's process. Several touch moved code (`PacketHeaderOptional`, `NetworkSession`). Do them before phase 1 or after the phase that moves the code, never inside a migration PR.
- **Mag-ACClient:** once the PRs merge, it copies `ACE.Networking` in, like the other ACE libraries.
