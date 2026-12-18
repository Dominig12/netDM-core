# IPC v2 contract (BYOND bridge <-> NetDM Host)

`ipc-2.0.json` is the single source of truth for the only supported wire contract.
There is no IPC 1.x compatibility path.

The contract defines:

- protocol version `2.0`, frame body ceiling, batch and pending-output limits, payload and
  staged-snapshot budgets, connection/pipe buffer limits;
- capabilities advertised in `hello`: `events`, `game_clock`, `generic_services`,
  `reconciliation`, `staged_snapshot`;
- control-plane operations `node.*`, `topology.*`, `service.*`, `clock.advance`,
  `snapshot.*`, `reconcile`, `ping`;
- data-plane operations `service.request`, `handler.response`, `cancel.request`;
- Host-to-DM events `handler.invoke`, `request.completed`;
- the closed list of machine-readable error codes.

## Generated files

| File | Role |
|---|---|
| `src/NetDM.Core/Contracts/IpcV2Contract.g.cs` | protocol constants, operations, events, capabilities and errors used by the Host |
| `dm/netdm_ipc_v2_version.g.dm` | `NETDM_IPC2_PROTOCOL_MAJOR` and `NETDM_IPC2_PROTOCOL_MINOR`, included before `dm/netdm_bridge.dm` |

Generate or verify them with:

```powershell
pwsh -NoProfile -File scripts/gen-ipc-v2-contract.ps1
pwsh -NoProfile -File scripts/gen-ipc-v2-contract.ps1 -Check
pwsh -NoProfile -File scripts/check-ipc-v2-contract.ps1
```

`check-ipc-v2-contract.ps1` verifies generated files, Host handlers/events/capabilities and
that the neutral Host listener contains no IPC 1.x or game-runtime paths.

## Session and envelopes

Transport is a local named pipe on Windows or a Unix domain socket on Linux. Every frame is
`uint32` big-endian length followed by UTF-8 JSON. The first frame must be `hello` with
protocol major/minor `2/0`, a nonempty `serverId` and numeric `roundEpoch`.

The Host returns a `welcome` containing `hostEpoch`, `roundEpoch`, `sessionId`, `streamId`,
`ownerFence`, limits and capabilities. Only one owner session may be active per Host
process; a competing connection receives `owner_busy`.

DM command envelope fields:

- `id` — local command identity;
- `protocol = "netdm-ipc"`, `version = 2`;
- `hostEpoch`, `roundEpoch`, `sessionId`, optional `streamId`;
- `sequence` — monotonic decimal text starting at `1`;
- `operation` and `payload`, or a bounded `batch` array of
  `{operation, correlationId, payload}` items;
- optional `correlationId`.

Host ACK echoes the command `id`, `operation`, `sequence`, `nextSequence` and `result`.
ACK confirms admission/validation, not completion of a delivered service request.
Events carry `kind = "event"`, monotonic `eventSequence`, `operation`, `requestId`,
`correlationId` and `payload`.

## Data and recovery semantics

- `service.request` schedules routing and simulated delivery. `handler.invoke` is emitted
  only when the forward delivery reaches the destination.
- BYOND executes the handler and sends `handler.response`. The response is routed and
  delivered independently before `request.completed` is emitted.
- Terminal completion is retained within bounded history; duplicate and late events are
  safe to ignore.
- `snapshot.begin` opens a staged candidate; `snapshot.item` adds bounded node/link/service
  descriptors; `snapshot.commit` validates and atomically replaces published state.
  `snapshot.abort`, invalid items, stale generations or a failed commit leave the previous
  snapshot intact.
- A new Host process has a new `HostEpoch`. A new session abandons uncompleted requests as
  `host_restarted` or `uncertain_outcome`; `reconcile` exposes retained outcomes.
- On overflow, stale session, sequence mismatch or invalid framing the bridge disconnects
  and requires renegotiation and snapshot reissue; it never replays uncertain commands.

See [docs/byond-bridge.md](../docs/byond-bridge.md) for the native/DM API and limits.
