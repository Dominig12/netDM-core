# BYOND native bridge and DM IPC v2 facade

The bridge consists of:

- `native/byond/netdm_bridge.cpp` — Win32 x86 `call_ext` DLL with bounded local queues,
  4-byte big-endian framing and a single IPC worker thread;
- `dm/netdm_bridge.dm` — DM transport/session/envelope layer;
- `dm/ssnetdm.dm` — bounded request facade with callbacks invoked in normal DM context;
- `dm/netdm_ipc_v2_version.g.dm` — generated protocol defines from `contracts/ipc-2.0.json`.

There is exactly one framed protocol (IPC v2). `NETDM_IPC_MODE`, JSON-lines mode and the
generated 1.2 operation procs were removed.

## Native ABI

The DLL exports the classic BYOND string-call ABI:

- `netdm_init()` — starts the worker and returns `"1"` or `"0"`;
- `netdm_send(json)` — accepts one UTF-8 JSON frame into the bounded outbound queue;
  `"1"` means **local enqueue accepted**, never Host ACK or delivery;
- `netdm_poll()` — returns one queued frame or an empty string; synthetic
  `{"bridge":"connected"}` / `{"bridge":"disconnected"}` events report local link changes;
- `netdm_status()` — JSON diagnostics: online state, queued counts/bytes, high-watermarks,
  loss counter and worker progress;
- `netdm_reconnect()` — forces a fresh connection without replaying uncertain commands;
- `netdm_shutdown()` — stops and joins the worker and clears local queues.

### Limits and backpressure

- Maximum frame body: `1 MiB` (exact boundary accepted; `1 MiB + 1` refused).
- Queue frame bounds: outbound 256, inbound 1024.
- Byte budgets: default 8 MiB per direction, override with `NETDM_QUEUE_BYTES` in the range
  `1 MiB + 1 .. 64 MiB`.
- Inbound overflow increments `lostResponses` and disconnects observably.
- Outbound refusal is synchronous (`netdm_send` returns `"0"`); a drained queue admits work
  again.
- On disconnect/reconnect, queued outbound frames are discarded, never replayed.

Windows named pipes use `NETDM_PIPE_NAME` (default `netdm-core`, current-user only).
Linux uses an absolute `NETDM_SOCKET_PATH` (default `/run/netdm/core.sock`) inside a private
directory; the Host holds a lock file and creates a `0660` socket.

## Include order

The game or standalone test world must include the generated version file before the bridge:

```dm
#include "netdm_ipc_v2_version.g.dm"
#include "netdm_bridge.dm"
#include "ssnetdm.dm"
```

## `/datum/netdm_bridge`

Owns:

- `initialize()`, `stop()`;
- `negotiate(server_id, round_epoch)` — sends v2 `hello`;
- `command(operation, payload, correlation_id)` and `batch(commands)` — v2 envelope and
  monotonic sequence;
- `pump(max_messages)` — bounded drain of local/pipe frames, handshake validation, stale
  epoch/session filtering and explicit recovery on lost queue/sequence/session errors;
- `submit_fields`, `request`, `clear_session`, `recover_session`;
- hooks `on_connection_lost()` and `on_resync_required(reason)`.

Session state includes `connected`, `owner_fence`, `host_epoch`, `round_epoch`,
`session_id`, `stream_id`, `command_sequence`, `dropped` and `last_error`.

## `/datum/ssnetdm`

The generic game-facing facade:

```dm
var/datum/ssnetdm/net = new
net.initialize()
net.set_handler(list(src, PROC_REF(on_handler)))
net.connect("world-server", round_number)

net.register_node("1", "1")
net.register_service("10", "2", "smoke.service", "1.0", list("get"), 1, "1")
net.advance_clock(world_tick)
var/correlation = net.send_request("1", "smoke.service", "get",
    list("value" = 42), list(src, PROC_REF(on_completion)),
    timeout_ticks = 600, ttl = 64, source_generation = "1", owner = "2")
```

The facade keeps at most `max_pending` callbacks (default 128), drains with a bounded
`pump()` budget (default 32), invokes callbacks only in DM execution context, stores
`last_ack`/`last_error`, contains duplicate/late completions, settles pending requests on
session replacement, and provides `reissue_snapshot`, `cancel_request`, `send_batch`,
`reconcile` and `handler_response`.

`send_request` returning a correlation ID means local native queue admission only. A later
`last_ack`/pending state `hostAck` confirms Host admission; `request.completed` reports the
terminal delivery result. Unknown outcomes are never automatically replayed with a new key.

## Verification

```powershell
pwsh -File native/byond/build.ps1 -Destination TestResults/p3-bridge
pwsh -File scripts/test-byond-bridge.ps1 -BridgeBuild TestResults/p3-bridge
pwsh -File scripts/test-byond-v2.ps1 -BridgeDll TestResults/p3-bridge/netdm_byond.dll
```

Expected markers:

- `NETDM_BRIDGE_READY`;
- `x86 BYOND string ABI -> framed IPC v2 -> x64 Host: PASS`;
- `NETDM_LIMITS_PASS`, `NETDM_QUEUES_PASS`;
- `NETDM_V2_DM_GENERIC_RPC_PASS`, `NETDM_V2_DM_SNAPSHOT_PASS`,
  `NETDM_V2_DM_RECONNECT_PASS`, `NETDM_V2_DM_PASS`.
