# IPC contract (DM bridge <-> C# Host)

The checked-in schema describes staged IPC **1.2**. Production peers must agree on the application
contract before opening a round, replacing its owner or changing its stream. The transport mode name
`v1` selects framing. The application protocol minor identifies the wire semantics; `1.1` is kept only
as the historical source and is not accepted on the staged wire.

`contracts/ipc-1.2.json` is the single machine-readable source of the netDM IPC 1.2 operation set
and wire constants. The DM bridge procs, both DM protocol-version headers and the C# constants are
**generated** from it and committed; no hand-written file keeps its own copy of the operation or proc list.

| File | Role |
|---|---|
| `contracts/ipc-1.2.json` | Source of truth (edited by hand). `contracts/ipc-1.1.json` is the historical 1.1 source. |
| `src/NetDM.Services/Contracts/IpcContract.g.cs` | Generated: protocol constants, `IpcOperations` consts, `IpcContract.DmToHost`/`HostToDm`, `ErrorCodes`. |
| `dm/netdm_bridge_ops.g.dm` | Generated: every operation proc of the core bridge (`/datum/netdm_bridge` and `/datum/netdm_bridge/v1/staged`). |
| `dm/netdm_ipc_version.g.dm`, `MOLOT: code/modules/netdm/netdm_ipc_version.g.dm` | Generated: `NETDM_IPC_PROTOCOL_MAJOR/MINOR` compiled before the bridge in each DME. |
| `MOLOT: code/modules/netdm/netdm_bridge_ops.g.dm` | Generated for the MOLOT copy: tabs, staged operations and the `research()` and `netrun()` families. `research()` also accepts `network_life`. |
| `dm/netdm_bridge.dm`, `MOLOT: code/modules/netdm/netdm_bridge.dm` | Hand-written transport core only; both are included by their DME together with the generated file. |

## Protocol versioning

The Host accepts exactly `protocol.major = 1`, `protocol.minor = 2` (the generated
`IpcContract.ProtocolMajor/ProtocolMinor`) for a staged session. `hello` is checked before the owner
slot, the round journal, the NETRUN round or the stream is touched. A missing `protocolMinor` is not
`0` and never selects a compatibility mode; `1.1` is rejected in both directions.

The only compatibility mode is the explicit developer stand: starting the Host with
`NetDM__AllowFramedLegacyProtocol=true` (or `1`) and the DM bridge with
`NETDM_IPC_PROTOCOL_MINOR=0` asks for framed protocol 1.0. The DM bridge still sends the field and
confirms the version echoed in the welcome before taking the owner fence; a rejected welcome leaves
the previous owner and stream untouched.
## Regeneration

```powershell
# core outputs only
pwsh -File scripts/gen-ipc-contract.ps1

# core + the vendored MOLOT copy
pwsh -File scripts/gen-ipc-contract.ps1 -GameRepository C:\path\to\MOLOT-BlueMoon-Station

# CI: regenerate in memory and fail on drift (exit 1); never writes
pwsh -File scripts/gen-ipc-contract.ps1 -Check
pwsh -File scripts/check-ipc-contract.ps1 -GameRepository C:\path\to\MOLOT-BlueMoon-Station
```

The generator is deterministic (array order from the JSON, sorted names where the order is irrelevant,
no timestamps). `-Check` normalizes CRLF/LF, so it passes on Windows and Linux checkouts alike.
`scripts/check-ipc-contract.ps1` additionally fails when a contract operation has no Host handler, when
an `IHostIpcModule` advertises an operation the contract does not list, or when a bridge file
hand-defines a proc that belongs in the generated file.

CI (`.github/workflows/build.yml`) runs `gen-ipc-contract.ps1 -Check` next to the IPC contract truth
check in both jobs. Both jobs check the core checkout. Passing these checks establishes
generated file parity and operation inventory for the selected copies.

## N3 contract acceptance

Each effectful operation declares request variants, response and error shape, the state
owner, session and generation fields, retry scope and the point at which an outcome can
become unknown. The first golden cases cover hello, operator lifecycle, door command and
effect acknowledgement, and restore and migration. Run them through the Host and both
DM codecs. Exercise valid messages, missing or invalid fields, unrelated and stale
sessions, and mismatched protocol versions in both directions. A rejected hello preserves
the active owner and stream. A stale or already retired command number cannot start a
new effect. Publication identifies the exact compatible SHA pair.

See [ADR-0011](../docs/netrun/adr/0011-n3-contract-and-runtime-ownership.md) for the
command lifecycle, application ACK and uncertainty semantics.

### Operator intents

The `netrun_execute` variant with `operator: true` and the `netrun_program` variant with `preset`
require `principal`, `endpoint`, `generation`, `session` and a positive `intent`. They share a sequence
within the bound operator session. Gaps are allowed. The Host compares the typed operation kind,
action or preset, and target. The scan target is implicit. `doorAccess` supplies the DM access check
when admitting a fresh door intent. The separate execution variant uses its existing `key`.

The world adapter can supply an optional `commandAccess` string on framed `invoke` and operator
`netrun_execute`. The Host carries it as opaque command metadata, including when a Shell command
dispatches a nested call. DM authorizes the target effect against the snapshot carried by the command.
An identical retry keeps the original snapshot.

A positive optional `intent` on framed `invoke` scopes a world-device effect to the stream and
the sender endpoint generation. A retry preserves the sequence and the original metadata.
The older `invoke_effect` spelling is accepted for existing bridge clients with the same scope.

Within the 64-number window, an identical action reads its original operation and its available
outcome. A repeated preset returns `duplicate` with the original process ID. Changing an intent's
parameters returns `intent_conflict`. An unrecorded number at or below the session watermark returns
`stale_intent`. A missing or non-positive `intent` returns `invalid_request`. Ship the DM and Host
changes for this draft 1.2 payload together.

## JSON shape

Top-level keys are sorted; every `operations[]` entry uses the same key set so the file stays diffable.
`fields[]` is the one array whose order is semantic: it is the DM proc's parameter order (and the order
of the JSON object entries sent on the wire).

```jsonc
{
  "contract": "netdm-ipc",
  "version": "1.2",
  "protocol": { "major": 1, "minor": 2, "frameBodyBytes": 1048576, ... },
  "errorCodes": [ ... ],            // closed transport/control-plane list; see errorCodeScope for what it covers
  "moduleOwners": { "netrun": { "module": "NetRunIpcModule", "operations": [ ... ] }, ... },
  "operations": [
    {
      "name": "endpoint_attach",
      "direction": "dm2host",       // dm2host | host2dm
      "dmProc": "endpoint_attach",  // bridge proc that frames it (hello -> negotiate, packet_receipts -> request_receipts)
      "wiredIn": "staged",          // staged (v1/staged proc) | legacy (base /datum/netdm_bridge proc) | once (hand-written)
      "copies": ["core", "molot"],  // which generated files contain the proc
      "family": "research",         // optional: one proc sends several ops through a prefix guard
      "requires": ["stream_id"],    // optional: leading null guard in the generated proc
      "fields": [
        { "json": "endpoint", "dm": "endpoint_id", "kind": "text" },
        { "json": "generation", "dm": "generation", "kind": "u64text" },
        { "json": "a", "dm": "node_id", "kind": "text" },
        { "json": "domain", "dm": "domain", "kind": "text", "default": "station" }
      ]
    }
  ],
  "procAliases": [ { "operation": "delivery_status", "dmProc": "delivery_status_message", ... } ]
}
```

Field keys: `json`, `dm`, `kind`, optional `default`, `optional`, `const`, `wire`, `param`.

| kind | Generated DM expression |
|---|---|
| `text` | parameter as-is |
| `u64text` | `num2text(x, 16)` (the bridge's decimal-string wire convention) |
| `int` | parameter as-is |
| `bool` | `!!x` |
| `list` | parameter, signature is `list/x` |
| `json` | parameter as-is (already JSON text) |
| `const` | the `const` value, no parameter |

`default` only affects the DM signature (`null`, `"domain"`, `TRUE`, `50`, ...). `wire` overrides the
expression for a derived parameter (`"interactive ? 1 : 0"` for `trafficClass`). `optional: true` appends
the field to the payload only when truthy (`topology_view`'s `sinceVersion`) and requires a `null`
default. `param: false` marks a field that reads a bridge variable instead of a proc parameter
(`packet_cancel` sends the bridge's `stream_id` without taking it as an argument). `family` operations are
sent through one generated proc with the legacy prefix guard
(`copytext(op, 1, 10) != "research_"`) plus one `op != "..."` clause per member that does not share the
prefix; the core copy accepts only `research_*`, the MOLOT copy also accepts `network_life`, exactly as
before.

`host2dm` entries describe the reply documents the bridge parses (welcome, stage_ack, submission,
receipt_page, game_status, error) with their `repliesTo` and `wireKeys`; they do not generate code.
`"copies"` is the per-copy marker: `core` gets the legacy `game_*`/`packet_*` procs, `molot` gets the
`netrun_*` family and the `network_life` member. Adding a new bridge copy means adding its copy name to
the JSON, the indentation table in the generator and a build file list entry.

## What remains hand-written (and why)

Only the transport core in `dm/netdm_bridge.dm` is not generated, because it is protocol mechanics
rather than an operation list:

- `initialize`, `stop`, `clear_session`, `negotiate` (the `hello` frame, `wiredIn: "once"`),
  `recover_session`, `request` (envelope, owner fence, `commandSequence`, `reset_request_id`);
- `request_receipts` (`packet_receipts`, `wiredIn: "once"`: one poll in flight, cursor clamp),
  `pump` (frame budget, stream fencing, dropped replies) and the `on_*` callbacks.

The C# side likewise keeps its dispatch, fence/sequence checks, stage machines and reply envelopes in
`PipeHostedService.cs`; the contract only tells it (and the bridge) which operations exist. The Host also
accepts development-only JSON-lines operations that no DM bridge sends (`route`, `batch`, `add_node`,
`remove_node`, `connect`, `disconnect`, `move_node`, `stats`, `game_radio_batch`); they are outside this
contract by design and remain in the Host switch.

## Adding or changing an operation

1. Edit `contracts/ipc-1.2.json` (operation, fields in signature order, copies, family membership).
2. Regenerate with the command above (add `-GameRepository` to refresh the MOLOT copy).
3. Make the Host accept it (dispatch arm or `IHostIpcModule`); `check-ipc-contract.ps1` fails otherwise.
4. Call the generated proc from DM code; never add an operation proc to the hand-written bridge.
5. Commit the JSON and every regenerated file together.
