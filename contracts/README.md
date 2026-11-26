# IPC contract (DM bridge <-> C# Host)

`contracts/ipc-1.1.json` is the single machine-readable source of the netDM IPC 1.1 operation set
and wire constants. The DM bridge procs and the C# constants are **generated** from it and committed;
no hand-written file keeps its own copy of the operation or proc list.

| File | Role |
|---|---|
| `contracts/ipc-1.1.json` | Source of truth (edited by hand). |
| `src/NetDM.Services/Contracts/IpcContract.g.cs` | Generated: protocol constants, `IpcOperations` consts, `IpcContract.DmToHost`/`HostToDm`, `ErrorCodes`. |
| `dm/netdm_bridge_ops.g.dm` | Generated: every operation proc of the core bridge (`/datum/netdm_bridge` and `/datum/netdm_bridge/v1/staged`). |
| `MOLOT: code/modules/netdm/netdm_bridge_ops.g.dm` | Generated: the same for the MOLOT copy (tabs, no legacy `game_*`/`packet_*`, plus `research()` allowing `network_life` and the `netrun()` family). |
| `dm/netdm_bridge.dm`, `MOLOT: code/modules/netdm/netdm_bridge.dm` | Hand-written transport core only; both are included by their DME together with the generated file. |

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
check in both jobs.

## JSON shape

Top-level keys are sorted; every `operations[]` entry uses the same key set so the file stays diffable.
`fields[]` is the one array whose order is semantic: it is the DM proc's parameter order (and the order
of the JSON object entries sent on the wire).

```jsonc
{
  "contract": "netdm-ipc",
  "version": "1.1",
  "protocol": { "major": 1, "minor": 1, "frameBodyBytes": 49152, ... },  // pasted from IpcFrames.cs / PipeHostedService.cs
  "errorCodes": [ ... ],            // closed transport/control-plane list; see errorCodeScope for what it covers
  "moduleOwners": { "research": { "module": "ResearchIpcModule", "operations": [ ... ] }, ... },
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

1. Edit `contracts/ipc-1.1.json` (operation, fields in signature order, copies, family membership).
2. Regenerate with the command above (add `-GameRepository` to refresh the MOLOT copy).
3. Make the Host accept it (dispatch arm or `IHostIpcModule`); `check-ipc-contract.ps1` fails otherwise.
4. Call the generated proc from DM code; never add an operation proc to the hand-written bridge.
5. Commit the JSON and every regenerated file together.
