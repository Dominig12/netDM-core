/// Generic DM-side network facade. It keeps callbacks out of the native worker,
/// drains Host replies in bounded batches and invokes callbacks only in the
/// normal DM execution context.
/datum/ssnetdm
    var/datum/netdm_bridge/bridge
    var/max_pending = 128
    var/poll_budget = 32
    var/request_serial = 0
    var/pump_events = 0
    var/accepted_events = 0
    var/late_events = 0
    var/stale_events = 0
    var/duplicate_completions = 0
    var/epoch_changes = 0
    var/rejected_requests = 0
    var/known_host_epoch = null
    var/known_session_id = null
    var/list/pending = list()
    var/list/completed_cache = list()
    var/list/completed_order = list()
    var/completed_limit = 64
    var/list/late_cache = list()
    var/list/late_order = list()
    var/list/last_error = null
    var/list/last_ack = null
    var/list/node_generations = list()
    var/list/handler_callback = null

/datum/ssnetdm/New(datum/netdm_bridge/bridge)
    src.bridge = bridge ? bridge : new /datum/netdm_bridge

/datum/ssnetdm/proc/initialize()
    return bridge.initialize()

/datum/ssnetdm/proc/stop()
    settle_pending("host_restarted", "shutdown")
    if(bridge)
        bridge.stop()
    known_host_epoch = null
    known_session_id = null

/datum/ssnetdm/proc/set_handler(callback)
    handler_callback = callback

/datum/ssnetdm/proc/register_node(node_id, generation, can_forward = TRUE, metadata = null)
    if(!bridge || !bridge.owner_fence)
        return null
    var/list/payload = list(
        "nodeId" = "[node_id]",
        "generation" = "[generation]",
        "canForward" = can_forward ? 1 : 0)
    if(istext(metadata))
        payload["metadata"] = metadata
    var/id = bridge.command("node.register", payload)
    if(id)
        node_generations["[node_id]"] = generation
    return id

/datum/ssnetdm/proc/register_service(service_id, owner, name, version, list/endpoints,
    generation = 1, owner_generation = null)
    if(!bridge || !bridge.owner_fence)
        return null
    if(isnull(owner_generation))
        owner_generation = node_generations["[owner]"]
    if(isnull(owner_generation))
        return null
    return bridge.command("service.register", list(
        "serviceId" = "[service_id]",
        "owner" = "[owner]",
        "nodeGeneration" = "[owner_generation]",
        "name" = name,
        "version" = version,
        "endpoints" = endpoints,
        "generation" = "[generation]"))

/datum/ssnetdm/proc/advance_clock(tick)
    if(!bridge || !bridge.owner_fence)
        return null
    return bridge.command("clock.advance", list("tick" = "[round(tick)]"))

/// Queue a generic service request and return its local correlation ID.
/// A non-null result means Local Enqueue Accepted by the native shim, not
/// Host ACK, delivery or completion.
/datum/ssnetdm/proc/send_request(source_node, service_name, endpoint, payload, callback,
    timeout_ticks = 600, ttl = 64, source_generation = null, owner = null)
    if(!bridge || !bridge.owner_fence || length(pending) >= max_pending)
        rejected_requests++
        return null
    if(isnull(source_generation))
        source_generation = node_generations["[source_node]"]
    if(isnull(source_generation))
        rejected_requests++
        return null
    request_serial++
    var/correlation = "req-[request_serial]"
    var/list/body = list(
        "correlationId" = correlation,
        "source" = "[source_node]",
        "sourceGeneration" = "[source_generation]",
        "service" = service_name,
        "endpoint" = endpoint,
        "payload" = islist(payload) ? payload : list(),
        "timeoutTicks" = timeout_ticks,
        "ttl" = ttl)
    if(!isnull(owner))
        body["owner"] = "[owner]"
    pending[correlation] = list(
        "callback" = callback,
        "state" = "queued",
        "created" = world.time)
    var/id = bridge.command("service.request", body, correlation)
    if(!id)
        pending.Remove(correlation)
        rejected_requests++
        return null
    pending[correlation]["bridgeId"] = id
    return correlation

/datum/ssnetdm/proc/handler_response(request_id, node_id, node_generation, applied,
    reason = null, payload = null)
    if(!bridge || !bridge.owner_fence)
        return null
    var/list/body = list(
        "requestId" = "[request_id]",
        "nodeId" = "[node_id]",
        "nodeGeneration" = "[node_generation]",
        "applied" = applied ? 1 : 0,
        "payload" = islist(payload) ? payload : list())
    if(istext(reason))
        body["reason"] = reason
    return bridge.command("handler.response", body)

/datum/ssnetdm/proc/cancel_request(correlation, reason = "cancelled")
    if(!bridge || !bridge.owner_fence || !pending[correlation])
        return null
    return bridge.command("cancel.request", list(
        "correlationId" = correlation,
        "reason" = reason))

/datum/ssnetdm/proc/reconcile()
    if(!bridge || !bridge.owner_fence)
        return null
    return bridge.command("reconcile", list())

/// Queue up to 64 control commands in one bounded IPC envelope.
/datum/ssnetdm/proc/send_batch(list/commands)
    if(!bridge || !bridge.owner_fence || !islist(commands) || !length(commands) || length(commands) > 64)
        rejected_requests++
        return null
    var/id = bridge.batch(commands)
    if(!id)
        rejected_requests++
    return id

/// Reissue an authoritative staged snapshot. Each command is locally queued;
/// commit is atomic on the Host side.
/datum/ssnetdm/proc/reissue_snapshot(snapshot_id, list/nodes, list/links, list/services)
    if(!bridge || !bridge.owner_fence)
        return FALSE
    if(!bridge.command("snapshot.begin", list("snapshotId" = snapshot_id)))
        return FALSE
    for(var/list/node in nodes)
        if(!bridge.command("snapshot.item", list(
            "snapshotId" = snapshot_id, "kind" = "node", "item" = node)))
            bridge.command("snapshot.abort", list("snapshotId" = snapshot_id))
            return FALSE
    for(var/list/link in links)
        if(!bridge.command("snapshot.item", list(
            "snapshotId" = snapshot_id, "kind" = "link", "item" = link)))
            bridge.command("snapshot.abort", list("snapshotId" = snapshot_id))
            return FALSE
    for(var/list/service in services)
        if(!bridge.command("snapshot.item", list(
            "snapshotId" = snapshot_id, "kind" = "service", "item" = service)))
            bridge.command("snapshot.abort", list("snapshotId" = snapshot_id))
            return FALSE
    return !!bridge.command("snapshot.commit", list("snapshotId" = snapshot_id))

/// Perform the handshake for a standalone or turn-based DM caller. A game
/// subsystem should instead call bridge.pump() from its bounded scheduler tick.
/datum/ssnetdm/proc/connect(server_id, round_epoch, timeout_ds = 150)
    if(!bridge.connected)
        var/deadline = world.time + timeout_ds
        while(world.time < deadline)
            bridge.pump(poll_budget)
            if(bridge.connected)
                break
            sleep(1)
    if(!bridge.connected)
        return FALSE
    if(!bridge.owner_fence)
        bridge.negotiate(server_id, round_epoch)
    var/deadline = world.time + timeout_ds
    while(world.time < deadline)
        pump(poll_budget)
        if(bridge.owner_fence && bridge.host_epoch && bridge.session_id)
            note_session()
            return TRUE
        sleep(1)
    return FALSE

/datum/ssnetdm/proc/pump(limit = poll_budget)
    var/list/messages = bridge.pump(limit)
    pump_events++
    for(var/list/message in messages)
        var/host_epoch = message["hostEpoch"]
        if(istext(bridge.host_epoch) && istext(host_epoch) && host_epoch != bridge.host_epoch)
            stale_events++
            continue
        note_session()
        var/kind = message["kind"]
        var/operation = message["operation"]
        if(kind == "event")
            if(operation == "handler.invoke")
                invoke_callback(handler_callback, message["payload"])
            else if(operation == "request.completed")
                handle_completion(message["payload"])
        else if(kind == "ack")
            last_ack = message
            if(message["ok"] != TRUE)
                last_error = message
                if(operation == "service.request")
                    var/rejected_correlation = message["correlationId"]
                    if(istext(rejected_correlation) && pending[rejected_correlation])
                        var/list/rejected = pending[rejected_correlation]
                        pending.Remove(rejected_correlation)
                        remember_completed(rejected_correlation)
                        invoke_callback(rejected["callback"], list(
                            "correlationId" = rejected_correlation,
                            "state" = "failed",
                            "failure" = message["error"],
                            "reason" = "host_ack_rejected"))
            else if(operation == "service.request")
                var/list/result = message["result"]
                var/correlation = result ? result["correlationId"] : message["correlationId"]
                if(istext(correlation) && pending[correlation])
                    pending[correlation]["state"] = "acknowledged"
                    pending[correlation]["hostAck"] = TRUE
        else if(kind == "error")
            last_error = message
    return length(messages)

/datum/ssnetdm/proc/note_session()
    if(isnull(bridge.session_id))
        return
    if(isnull(known_session_id))
        known_session_id = bridge.session_id
        known_host_epoch = bridge.host_epoch
        return
    if(bridge.session_id != known_session_id)
        var/failure = bridge.host_epoch != known_host_epoch ? "host_restarted" : "uncertain_outcome"
        settle_pending(failure, "session_replaced")
        epoch_changes++
        known_session_id = bridge.session_id
        known_host_epoch = bridge.host_epoch

/datum/ssnetdm/proc/handle_completion(list/payload)
    if(!islist(payload))
        return
    var/correlation = payload["correlationId"]
    if(!istext(correlation))
        correlation = "[payload["requestId"]]"
    if(completed_cache[correlation])
        duplicate_completions++
        return
    if(!pending[correlation])
        late_events++
        remember_late(correlation, payload)
        return
    var/list/entry = pending[correlation]
    pending.Remove(correlation)
    remember_completed(correlation)
    accepted_events++
    invoke_callback(entry["callback"], payload)

/datum/ssnetdm/proc/settle_pending(failure, reason)
    for(var/correlation in pending.Copy())
        var/list/entry = pending[correlation]
        pending.Remove(correlation)
        remember_completed(correlation)
        var/list/event = list(
            "correlationId" = correlation,
            "state" = "failed",
            "failure" = failure,
            "reason" = reason)
        invoke_callback(entry["callback"], event)

/datum/ssnetdm/proc/remember_completed(correlation)
    completed_cache[correlation] = TRUE
    completed_order += correlation
    while(length(completed_order) > completed_limit)
        var/oldest = completed_order[1]
        completed_order.Cut(1, 2)
        completed_cache.Remove(oldest)

/datum/ssnetdm/proc/remember_late(correlation, list/payload)
    if(length(late_order) >= 64)
        var/oldest = late_order[1]
        late_order.Cut(1, 2)
        late_cache.Remove(oldest)
    late_order += correlation
    late_cache[correlation] = payload

/datum/ssnetdm/proc/invoke_callback(callback, list/event)
    if(isnull(callback))
        return
    if(islist(callback))
        if(length(callback) >= 2)
            call(callback[1], callback[2])(event)
        return
    if(hascall(callback, "Invoke"))
        call(callback, "Invoke")(event)
