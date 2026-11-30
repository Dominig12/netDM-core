# BYOND x86 → NetDM.Host x64 native bridge

For framed V1 over a Windows pipe or Linux Unix socket, see the
[integration contract and real DreamDaemon smoke commands](integration-contracts.ru.md).
The original Windows JSON-lines development mode is documented below.

In the current framed bridge candidate, the body limit is 1 MiB. Win32 lazily
allocates a 1 MiB plus NUL answer buffer in Win32 fiber-local storage (FLS).
The result belongs to the caller until its next ABI response or DLL unload.
The FLS callback releases storage on caller exit or dynamic unload. Shutdown
joins the IPC worker before closing its wake event. [Win32 FLS callback](https://learn.microsoft.com/en-us/windows/win32/api/winnt/nc-winnt-pfls_callback_function).
The rebuilt DLL passed the x86 ABI smoke and a 3,072-node topology in DreamDaemon.
Exact boundary and unload tests are tracked in [NET-021](agent/tasks/NET-021.md).

`native/byond/test_limits.cpp` owns the exact ABI boundary checks and needs no
.NET host: it hosts the pipe peer itself and verifies a framed body of exactly
1 MiB (byte-identical, NUL-terminated), observable refusal at 1 MiB + 1, the full
4-byte length header above 64 KiB, the legacy 60 KiB limit in both directions,
and repeated `init`/`shutdown` plus `LoadLibrary`/`FreeLibrary` cycles.
`scripts/test-byond-bridge.ps1` runs it after the live ABI smoke.

## Shared DM files

Some DM files are vendored into the game checkout from this repository. They are
generated, not copied by hand: `scripts/gen-dm-shared.ps1` writes the block between
`// >>> NETDM_SHARED <name>` and `// <<< NETDM_SHARED <name>` in the game file from
the canonical `netDM-core` source and verifies it with `-Check` (also in
`check-all -Only host` and CI). Game-only integration code lives after the end
marker and must not reference netDM-core internals in the other direction: the
canonical source may only call the overridable hooks (`command_applied`,
`observe_event`), never `SSnetdm_observe` or the service lane directly.

`netdm_services.dm` is generated this way; the game instantiates
`/datum/netdm_effect_dispatcher/game`, which overrides the hooks and keeps the
weak endpoint registry. DM only accepts inherited-proc overrides when the child
path omits `/proc/` (`/datum/parent/child/proc_name()`), which is why the hook
declarations in the game tail look that way.
## Architecture

```text
BYOND DreamDaemon (32-bit / Win32)
  | call_ext("netdm_byond.dll", "netdm_send")(json)
  | call_ext("netdm_byond.dll", "netdm_poll")()
  v
netdm_byond.dll (native x86 C++, no CLR dependency)
  | bounded queues + background worker; connection state + overflow counter
  | named pipe: \\.\pipe\netdm-core (UTF-8 JSON lines)
  v
NetDM.Host (64-bit .NET 10)
  | PipeHostedService [JSON request correlation]
  | GameNetworkService [independent, live game graph and radio medium]
  | PriorityWorkScheduler -> RadioPacketTransport -> PacketTickRunner (100ms)
  | bounded receipt stream -> pipe -> shim -> BYOND
```

This is a **local trusted-process development bridge**, not a network
server. The named-pipe endpoint is not authenticated and must only be
available to the intended local game server account. DreamDaemon must
permit trusted DLL access; on newer BYOND versions use `call_ext()`,
not regular proc `call()`. Native exports use the classic string ABI
with `__cdecl`; all arguments passed to DLL are strings. Consult
BYOND's official `call_ext` documentation for DLL trust rules.

## Queue byte budgets and telemetry

Both native queues are bounded by frame count and by accumulated body bytes.
The default budget is 8 MiB per direction (16 MiB of queued bodies in total).
The range for `NETDM_QUEUE_BYTES` is 1 MiB + 1 through 64 MiB. Out-of-range
values use the default. A maximum-sized frame fits in an empty queue.
The answer buffer, in-flight frames and encoding/decoding allocations have
their own memory costs. A stream of valid frames can fill the inbound queue.

- `netdm_send` checks the prospective outbound size before enqueue and returns
  `"0"` on refusal; space is released when the worker pops a frame, on
  disconnect, reconnect and shutdown.
- Inbound overflow keeps the framed mode policy: the frame is refused,
  `lostResponses` is incremented and the shim disconnects/resynchronizes instead
  of growing memory; legacy mode keeps dropping the oldest complete line.
- `netdm_status` exposes `outboundBytes`, `inboundBytes`, `queueByteLimit`,
  `peakOutboundBytes` and `peakInboundBytes` next to `outboundQueued`/
  `inboundQueued` for measurement.
- `netdm_queues_test.exe` (`native/byond/test_queues.cpp`) checks the single
  maximum frame, an inbound flood refusal, outbound refusal/drain/recovery and
  reports its own peak working set. The station measurement and stronger
  recovery assertions are tracked in [NET-026](agent/tasks/NET-026.md).

`netdm_limits_test.exe` requires zero additional handles after calls and after
each init/shutdown cycle within a load. At unload the test compares against an
idle load of the same DLL. The idle allowance is capped at two on static MinGW
and zero on MSVC. The MinGW and DreamDaemon validation is recorded in
[NET-021](agent/tasks/NET-021.md).
## Build

The bridge crosses the BYOND process boundary as a **Win32 (x86) DLL**, even
though NetDM.Host is x64. Two build paths produce the same artifact.

### Portable local build (no Visual Studio, no Docker)

`native/byond/build.ps1` keeps its toolchain inside the bridge sources folder.
On the first run it downloads a pinned 32-bit MinGW-w64 archive into
`native/byond/toolchain/` (Git ignores `toolchain/`, `build/` and `out/`),
verifies its SHA-256, configures CMake and builds:

```powershell
pwsh -File native/byond/build.ps1
# Built: native/byond/out/netdm_byond.dll + netdm_bridge_test.exe
pwsh -File native/byond/build.ps1 -Destination TestResults/p3-bridge -Clean
```

CMake is taken from `PATH` when available; otherwise the script downloads a
pinned portable CMake into the same toolchain folder. The same compiler is
wired into `native/byond/CMakePresets.json` as the `mingw-i686` preset, so
CLion, Rider or a manual `cmake --preset mingw-i686` build uses it after the
first run of the script. The script then checks
that both binaries are i386 PE images, that the DLL exports `netdm_init`,
`netdm_send`, `netdm_poll`, `netdm_status`, `netdm_reconnect` and
`netdm_shutdown`, and that no MinGW runtime DLL (`libstdc++`, `libgcc`,
`libwinpthread`) is imported. A successful run ends with
`NETDM_BRIDGE_READY arch=i386 ...`.

Air-gapped machines: put the pinned archive into
`native/byond/toolchain/downloads/` and add `-Offline`; `-ToolchainArchive`
points at a copy elsewhere. `-CMake <path>` selects an installed CMake.
The archive URL, file name and SHA-256 are pinned at the top of the script.
Beyond the bridge itself, a machine needs .NET 10 for NetDM.Host and BYOND 516
for the DreamDaemon tests (see [testing guide](testing-guide.ru.md)).

The integration harness uses the same output and starts the x64 Host itself:

```powershell
pwsh -File scripts/test-byond-bridge.ps1 -BridgeBuild native/byond/out
```

### Visual Studio / CMake path

Machines with the Visual Studio C++ x86 toolchain can keep using CMake
directly:

```powershell
dotnet build src/NetDM.Host/NetDM.Host.csproj -c Release
cmake -S native/byond -B native/byond/build -G "Visual Studio 18 2026" -A Win32
# Or use -G "Visual Studio 17 2022" on VS 2022 machines.
cmake --build native/byond/build --config Release
# Built: native/byond/build/Release/netdm_byond.dll
```

Use a **Win32** DLL even though Host is x64. It has no .NET dependency.
The DLL must be visible in the BYOND bin/trusted path; see official docs.

The automated integration harness builds and launches the x64 Host and
tests the 32-bit native exports against its real named-pipe service:

```powershell
./scripts/test-byond-bridge.ps1
```

It prefers Visual Studio when `vswhere` finds the C++ workload and falls
back to the portable toolchain otherwise; `-BridgeBuild <dir>` skips the
build step entirely.

## DM integration

```dm
#include "dm/netdm_bridge.dm"

// In your SS13 networking subsystem (pseudo-integration):
var/datum/netdm_bridge/netdm

// Initialize once, after Host has started:
netdm = new
netdm.initialize()

netdm.game_add_node(1, 0, 0)
netdm.game_add_node(2, 10, 0)
netdm.game_radio(1, 14, 1)
netdm.game_radio(2, 14, 1)

// The return value is the *native outbound queue command ID*.
// The pipe will return a separate packet acceptance payload.
var/command_id = netdm.packet_send(1, 2, 96, "session42:cmd83", TRUE, 30)

// On each subsystem tick, bounded work with no blocking I/O:
netdm.pump(32)
netdm.request_receipts(64)
```

Do not block the BYOND tick awaiting `packet_send` completion. The
`pump` return contains decoded response objects. Override the
`on_packet_submitted`, `on_packet_receipt`,
`on_connection_lost`, `on_resync_required` callbacks and store
application request state yourself.

## Supported JSON pipe commands

Each JSON-line message has unique `id` (caller correlation token)
and `op`; response echoes `id` with `ok`.

- `game_add_node`: `a` node ID, `x`, `y`, `z`;
  `game_move_node`: same fields.
- `game_remove_node`: `a` ID.
- `game_connect`: `a`, `b` IDs, `cost`; `game_disconnect` same.
- `game_batch`: `changes` array of 1..4096 topology commands.
  Both the radio grid and physical topology are published atomically
  by `SharedMediumNetwork.ApplyExternalTopology`.
- `game_radio`: `a`, `enabled` (false removes the radio profile),
  `range`, `channel`, `radioCost`.
- `game_stats`: packet stats, radio stats, game stream UUID,
  ticking counters and node counts.
- `packet_send`: `a`, `b`, `bytes`, `requestId` (max 128 chars),
  `trafficClass` (0 background, 1 interactive), optional
  `timeoutTicks` (1..900). Its response has `submission` with
  `accepted`, `streamId`, `packetId` and `rejection`
  (0 none / 1 invalid route / 2 full / 3 congestion / 4 route
  scheduler busy). `ok` means the command was parsed, not
  that it was delivered.
- `packet_receipts`: `afterSequence` (default 0), `limit`
  (1..256, default 128), optional `streamId`. The response has
  `receiptPage` with `streamId`, `gap`, `nextSequence` and
  terminal events. An invalid stream returns `stream_changed`.
- `packet_cancel`: `streamId`, `packetId`. Response
  `cancelled=true` only for an outstanding packet in that stream.

**Important boundaries and failure behavior**

- A native `netdm_send` result of `"1"` means only the JSON request
  entered the native outbound queue; `submission.accepted=true`
  means only the C# transport enqueued the packet; a
  `status=Delivered` transport receipt means the simulated radio
  route completed. None indicates the target game object actually
  executed a command; the receiving DM system must send a separate
  **application-level ACK**.
- On disconnect, the shim clears unsent commands but **never replays**
  already submitted commands because it cannot know whether the x64
  Host processed them. It emits a `bridge=disconnected` event.
  `netdm_status` exposes `lostResponses` for native inbox overflow.
  Consumer should mark in-flight requests `unknown`, resynchronize
  using the game `streamId`/receipt cursor and verify target state
  before retrying irreversible operations.
- `PacketId` is local to one `StreamId` and may repeat after Host
  restart. `RequestId` is an opaque correlation tag, not replay
  protection. Duplicate send commands create duplicate packets.
- The engine has its **own** topology, separate from the legacy
  observability graph and benchmark. This prevents benchmark resets
  from invalidating an active gameplay network.
- The current wire format is a **development JSON-lines protocol**,
  capped at 64 KiB incoming / 60 KiB shim outbound. The native DLL
  bounds its outbound queue (256 requests) and inbound mailbox
  (1024 replies); the host bounds route workers, packet capacity,
  reroute tickets and receipt retention (8192 events for gameplay).
  High-volume use will require a versioned framed protocol, security,
  admission semantics and DM lifecycle integration.
- IDs crossing DM as JSON numbers should remain within BYOND's
  numerical precision; a future version should send 64-bit IDs as
  decimal strings to eliminate floating-point truncation.
- The legacy GitHub CI test invokes the ABI from a 32-bit Windows test
  executable. The V1 world harness runs real DreamMaker and DreamDaemon
  on each platform with a standalone fixture.


## Live SS13 topology in Observatory

Open `http://127.0.0.1:5087` after starting NetDM.Host, choose
**SS13 · LIVE GAME** in *Topology explorer*, and select a BYOND Z-level.
**FIT** frames game nodes on the selected layer. The viewer refreshes
as devices are added, removed, moved or connected. Physical cables are
shown as edges; wireless occupancy as channel-domain cells without
creating fake pairwise radio edges. Selecting a device shows its ID,
coordinates, wired link count, radio range and channel.

**BENCHMARK** still reads its independent synthetic graph.
`GET /api/game/summary` shows graph counts and Z-level bounds;
`GET /api/game/map` accepts the benchmark map viewport filters but reads
the actual `GameNetworkService.Snapshot`.

Local pipe commands: `game_reset` replaces the game graph, queues and
receipt stream. `game_radio_batch` applies 1..256 profiles. Only one SS13
process may own the Host game graph at a time: do not attach independent
game servers to one development Host. HTTP observation is localhost-only.
