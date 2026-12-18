/world
    fps = 20

/world/New()
    ..()
    world.log = file("v2.log")
    spawn(0)
        var/datum/netdm_v2_smoke/test = new
        var/result = test.exercise()
        test.net.stop()
        world.log << (result ? "NETDM_V2_DM_FAIL [result]" : "NETDM_V2_DM_PASS")
        shutdown()

/datum/netdm_v2_smoke
    var/datum/netdm_bridge/bridge = new
    var/datum/ssnetdm/net
    var/completions = 0
    var/handlers = 0
    var/list/last_completion = null
    var/list/last_handler = null

/datum/netdm_v2_smoke/New()
    net = new(bridge)
    net.set_handler(list(src, PROC_REF(on_handler)))

/datum/netdm_v2_smoke/proc/on_handler(list/payload)
    handlers++
    last_handler = payload
    net.handler_response(payload["requestId"], payload["nodeId"], payload["nodeGeneration"],
        TRUE, null, list("ok" = TRUE, "serial" = handlers, "echo" = payload["body"]))

/datum/netdm_v2_smoke/proc/on_completion(list/payload)
    completions++
    last_completion = payload

/datum/netdm_v2_smoke/proc/pump_until(condition_type, expected, timeout_ds = 100)
    var/deadline = world.time + timeout_ds
    while(world.time < deadline)
        net.pump()
        if(condition_type == "ack" && net.pending[expected] && net.pending[expected]["hostAck"])
            return TRUE
        if(condition_type == "handlers" && handlers == expected)
            return TRUE
        if(condition_type == "completions" && completions == expected)
            return TRUE
        sleep(1)
    return FALSE

/datum/netdm_v2_smoke/proc/advance_until(condition_type, expected, start_tick, steps = 24)
    var/tick = start_tick
    for(var/i = 1 to steps)
        net.advance_clock(tick)
        if(pump_until(condition_type, expected, 10))
            return TRUE
        tick += 5
    return FALSE

/datum/netdm_v2_smoke/proc/register_basic()
    if(!net.register_node("1", "1"))
        return "node A local enqueue"
    if(!net.register_node("2", "1"))
        return "node B local enqueue"
    if(!bridge.command("topology.add_link", list(
        "linkId" = "1", "source" = "1", "destination" = "2", "cost" = 1,
        "baseLatencyTicks" = 1, "bytesPerTick" = 64, "queueCapacityBytes" = 4096,
        "generation" = "1")))
        return "forward link local enqueue"
    if(!bridge.command("topology.add_link", list(
        "linkId" = "2", "source" = "2", "destination" = "1", "cost" = 1,
        "baseLatencyTicks" = 1, "bytesPerTick" = 64, "queueCapacityBytes" = 4096,
        "generation" = "1")))
        return "reverse link local enqueue"
    if(!net.register_service("1", "2", "smoke.service", "1.0", list("get"), 1, "1"))
        return "service local enqueue"
    return null

/datum/netdm_v2_smoke/proc/replace_snapshot()
    var/list/nodes = list(
        list("nodeId" = "7", "generation" = "3"),
        list("nodeId" = "8", "generation" = "3"))
    var/list/links = list(
        list("linkId" = "10", "source" = "7", "destination" = "8", "cost" = 2,
            "baseLatencyTicks" = 1, "bytesPerTick" = 64, "queueCapacityBytes" = 4096,
            "generation" = "1"),
        list("linkId" = "11", "source" = "8", "destination" = "7", "cost" = 2,
            "baseLatencyTicks" = 1, "bytesPerTick" = 64, "queueCapacityBytes" = 4096,
            "generation" = "1"))
    var/list/services = list(
        list("serviceId" = "10", "owner" = "8", "ownerNodeGeneration" = "3",
            "name" = "replacement", "version" = "1", "endpoints" = list("run"),
            "generation" = "4"))
    if(!net.reissue_snapshot("v2-snapshot", nodes, links, services))
        return "snapshot local enqueue"
    return null

/datum/netdm_v2_smoke/proc/exercise()
    if(!net.initialize())
        return "native initialize"
    if(!net.connect("dreamdaemon-v2", "7"))
        return "v2 handshake"
    var/problem = register_basic()
    if(problem)
        return problem
    var/correlation = net.send_request("1", "smoke.service", "get",
        list("sample" = 42), list(src, PROC_REF(on_completion)))
    if(!correlation)
        return "service.request local enqueue"
    if(!pump_until("ack", correlation))
        return "Host ACK before clock"
    if(handlers != 0 || completions != 0)
        return "game handler must wait for game clock"
    if(!advance_until("handlers", 1, 10))
        return "handler.invoke after game clock"
    var/list/handler_body = last_handler["body"]
    if(last_handler["nodeId"] != "2" || last_handler["endpoint"] != "get" || !islist(handler_body) || handler_body["sample"] != 42)
        return "handler.invoke payload"
    // handler.response and clock.advance are queued in order on the same bridge.
    if(!advance_until("completions", 1, 30))
        return "request.completed after reverse delivery"
    var/list/completion_body = last_completion["body"]
    var/list/completion_echo = islist(completion_body) ? completion_body["echo"] : null
    if(last_completion["state"] != "completed" || last_completion["outcome"] != "applied" || last_completion["failure"] != "none" || !islist(completion_body) || completion_body["ok"] != TRUE || !islist(completion_echo) || completion_echo["sample"] != 42)
        return "completed payload [json_encode(last_completion)]"

    // Duplicate and unknown late completions are safely contained in DM context.
    var/duplicates = net.duplicate_completions
    net.handle_completion(last_completion)
    if(net.duplicate_completions != duplicates + 1 || completions != 1)
        return "duplicate completion"
    var/late = net.late_events
    net.handle_completion(list("correlationId" = "late-unknown", "state" = "completed"))
    if(net.late_events != late + 1 || completions != 1)
        return "late completion"

    // Reissue the full authoritative network snapshot from DM and use it.
    problem = replace_snapshot()
    if(problem)
        return problem
    var/snapshot_correlation = net.send_request("7", "replacement", "run",
        list("value" = 7), list(src, PROC_REF(on_completion)),
        timeout_ticks = 600, ttl = 64, source_generation = "3", owner = "8")
    if(!snapshot_correlation)
        return "snapshot request local enqueue"
    if(!pump_until("ack", snapshot_correlation))
        return "snapshot request Host ACK"
    var/previous_handlers = handlers
    if(!advance_until("handlers", previous_handlers + 1, 50))
        return "snapshot handler.invoke"
    if(last_handler["nodeId"] != "8" || last_handler["nodeGeneration"] != "3")
        return "snapshot service owner generation"
    if(!advance_until("completions", 2, 80))
        return "snapshot request completion"
    completion_body = last_completion["body"]
    completion_echo = islist(completion_body) ? completion_body["echo"] : null
    if(last_completion["state"] != "completed" || !islist(completion_echo) || completion_echo["value"] != 7)
        return "snapshot request payload"

    // Reconnect: a pending request is settled locally, then DM reissues the snapshot.
    var/reconnect_correlation = net.send_request("7", "replacement", "run",
        list("value" = 9), list(src, PROC_REF(on_completion)),
        timeout_ticks = 600, ttl = 64, source_generation = "3", owner = "8")
    if(!reconnect_correlation)
        return "reconnect request local enqueue"
    if(!pump_until("ack", reconnect_correlation))
        return "reconnect request Host ACK"
    bridge.recover_session("v2_reconnect")
    if(!net.connect("dreamdaemon-v2", "8"))
        return "v2 reconnect handshake"
    if(!pump_until("completions", 3))
        return "pending request must settle on session replacement"
    if(last_completion["state"] != "failed" || !(last_completion["failure"] in list("host_restarted", "uncertain_outcome")))
        return "reconnect terminal status [json_encode(last_completion)]"
    problem = replace_snapshot()
    if(problem)
        return "reconnect [problem] [json_encode(net.last_error)]"
    var/recovered_correlation = net.send_request("7", "replacement", "run",
        list("value" = 11), list(src, PROC_REF(on_completion)),
        timeout_ticks = 600, ttl = 64, source_generation = "3", owner = "8")
    if(!recovered_correlation)
        return "recovered request local enqueue"
    if(!pump_until("ack", recovered_correlation))
        return "recovered request Host ACK [json_encode(net.last_error)]"
    var/previous = handlers
    if(!advance_until("handlers", previous + 1, 120))
        return "recovered handler.invoke [json_encode(net.last_error)]"
    if(!advance_until("completions", 4, 160))
        return "recovered request completion"
    completion_body = last_completion["body"]
    completion_echo = islist(completion_body) ? completion_body["echo"] : null
    if(last_completion["state"] != "completed" || !islist(completion_echo) || completion_echo["value"] != 11)
        return "recovered payload"
    world.log << "NETDM_V2_DM_GENERIC_RPC_PASS"
    world.log << "NETDM_V2_DM_SNAPSHOT_PASS"
    world.log << "NETDM_V2_DM_RECONNECT_PASS"
    return null

