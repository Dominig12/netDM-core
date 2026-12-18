# netDM-core

**Status:** full neutral network core, Host process and BYOND/DM integration are implemented
for IPC v2. The legacy IPC 1.x stack, server-side game domains and donor `NetRun.*`
projects have been removed; there is no backwards-compatibility layer. BlueMoon gameplay
integration is intentionally not part of this repository.

The architecture source of truth is the recovered research specification captured in
[docs/netrun/target-architecture.md](docs/netrun/target-architecture.md) and
[ADR-0012](docs/netrun/adr/0012-netdm-runtime-boundary-and-clock.md).

## Responsibilities

| Component | Owns |
|---|---|
| BYOND / DM | Game world, game rules, permissions, NETRUN, handlers and effects |
| NetDM Host | Nodes, topology, services, routing, transport, request lifecycle and Game Clock |
| Native BYOND bridge | Bounded local queues, framing and non-blocking enqueue/poll ABI |
| `NetDM.BenchmarkHost` | Synthetic research and benchmark tooling, isolated from production Host |
| TGUI / game UI | Projections from DM and intents into DM; not present in this repository |

The Host is not a second game runtime. It never owns Research, Messenger, Cameras, Machines,
Shell or NETRUN logic. A service request passes through routing and simulated transport;
the handler executes in BYOND, and its response takes an independent reverse delivery.

## Architecture

The dependency direction is:

```text
Host / IPC -> Services -> Transport -> Routing -> Topology -> Nodes -> Primitives
```

`NetDM.Core` contains the neutral implementation:

- `Primitives/` — typed IDs, generations and epochs;
- `Nodes/` — node/interface descriptors, generations and `NodeRegistry`;
- `Topology/` — immutable versioned snapshots;
- `Routing/` — `IRouteResolver` and Dijkstra correctness baseline;
- `Transport/` — discrete per-hop delivery on the monotonically advanced Game Clock with
  latency, bandwidth, bounded byte queues, TTL, link generations and reverse delivery;
- `Services/` — `ServiceRegistry` and the idempotent request lifecycle;
- `Authority/` — `AuthoritativeNetworkRuntime`, the single writer owning all mutable network
  state, bounded command admission, route workers and the event outbox.

The generic `SharedMediumNetwork`, spatial index, `RadioPacketTransport`,
`PriorityWorkScheduler` and compact/A* routing implementations are retained where covered
by correctness tests; they are used by the benchmark/research host and are not exposed as a
second production request path.

## Repository layout

```text
src/NetDM.Core/          neutral network model, authority, transport and IPC v2 contract
src/NetDM.Host/          production Host process, IPC v2 listener, readiness and metrics
src/NetDM.Benchmarks/    isolated synthetic benchmark implementations
src/NetDM.BenchmarkHost/ benchmark/Observatory process (port 5080 by default)
dm/                      BYOND IPC v2 transport, generic bridge and SSnetDM facade
native/byond/            Win32 x86 call_ext bridge, framing and bounded queues
contracts/               IPC 2.0 JSON contract and generated-file documentation
tests/                   neutral core tests, Host IPC test and DreamDaemon v2 world
scripts/                 architecture guard, contract generation and verification helpers
docs/                    active architecture, verification and implementation notes
```

## IPC v2

`contracts/ipc-2.0.json` is the only wire contract. Generated artifacts are checked by:

```powershell
pwsh -File scripts/gen-ipc-v2-contract.ps1 -Check
pwsh -File scripts/check-ipc-v2-contract.ps1
```

The host/transport details are documented in [contracts/README.md](contracts/README.md) and
[docs/byond-bridge.md](docs/byond-bridge.md). Key properties:

- one active owner session per Host process;
- `HostEpoch`, round epoch, session ID, monotonic command/event sequence and owner fence;
- bounded frames (1 MiB), batches (64 operations), pending output bytes and payloads;
- local enqueue acceptance is distinct from Host ACK and terminal completion;
- control-plane commands mutate the network directly; data-plane `service.request` and
  `handler.response` always traverse routing/transport;
- staged snapshots are validated and atomically committed or rolled back;
- reconnect creates a new session epoch and explicitly settles pending work.

### Host endpoints

The production Host is localhost-only by default (`NetDM:HttpPort`, default `5087`):

- `GET /api/health` — liveness, protocol version, process ID and Host epoch;
- `GET /api/network/authority` — writer, routing, transport and queue counters;
- `GET /api/metrics` — authority, scheduler and working-set telemetry;
- `GET /api/scheduler` — bounded scheduler counters;
- `GET /api/readiness/ipc` — framed IPC listener readiness;
- `GET /api/readiness/network` — listener, writer, active v2 session and liveness freshness.

Optional `NetDM:ReadinessPort` exposes only the two readiness routes. The benchmark
Observatory remains in `NetDM.BenchmarkHost` on its own port.

### BYOND DM API

Include the generated version defines before the bridge and facade:

```text
#include "netdm_ipc_v2_version.g.dm"
#include "netdm_bridge.dm"
#include "ssnetdm.dm"
```

`/datum/netdm_bridge` handles native queue/framing admission and session recovery;
`/datum/ssnetdm` provides `register_node`, `register_service`, `advance_clock`,
`send_request`, `handler_response`, `cancel_request`, `reconcile`, `send_batch`,
`reissue_snapshot`, bounded `pump` and callbacks invoked only in DM context.

## Build and checks

Requirements: .NET SDK 10, PowerShell 7. Native Windows bridge tests additionally need
BYOND and the pinned MinGW toolchain used by `native/byond/build.ps1`.

```powershell
dotnet build src/NetDM.Host -c Release
dotnet build src/NetDM.BenchmarkHost -c Release
dotnet run --project tests/NetDM.SmokeTests -c Release
pwsh -File tests/host-ipc.ps1
pwsh -File scripts/check-architecture.ps1

pwsh -File scripts/check-all.ps1 -Only host
pwsh -File scripts/check-all.ps1 -Only bridge
```

The bridge group builds `netdm_byond.dll`, runs native ABI limit/queue tests, opens a real
IPC v2 connection from the x86 shim to the x64 Host, and runs a real DreamDaemon world.
Results are written under `TestResults/check-all-*`.

See [docs/testing-guide.ru.md](docs/testing-guide.ru.md) for the command-level guide.
