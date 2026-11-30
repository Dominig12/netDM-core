// A standalone BYOND DM adapter for the classic call_ext() string ABI.
// Include in a .dme; the x86 bridge must be trusted by DreamDaemon.
// Ordinary calls only access bounded local queues. stop() joins the worker.
// The operation procs themselves are generated into netdm_bridge_ops.g.dm from
// contracts/ipc-1.2.json; the DME must include both files.
#ifndef NETDM_DLL
#define NETDM_DLL "netdm_byond.dll"
#endif

/datum/netdm_bridge
    var/serial = 0
    var/ready = FALSE
    var/stream_id = null
    var/receipt_cursor = 0
    var/receipt_pending = FALSE
    var/receipt_request_id = null
    var/last_lost_responses = 0
    var/framed = FALSE
    var/protocol_minor = 0
    var/handshake_minor = 0
    var/connected = FALSE
    var/owner_fence = null
    var/command_sequence = 0
    var/handshake_request_id = null
    var/reset_request_id = null
    var/session_deadline = 0
    var/receipt_deadline = 0
    /// Replies pump() discarded (outside the current stream or session reset) and the last one, for diagnostics.
    var/dropped = 0
    var/last_dropped = null

/datum/netdm_bridge/v1
    framed = TRUE

/datum/netdm_bridge/v1/staged
    protocol_minor = NETDM_IPC_PROTOCOL_MINOR

/datum/netdm_bridge/proc/initialize()
    ready = (call_ext(NETDM_DLL, "netdm_init")() == "1")
    return ready

/datum/netdm_bridge/proc/stop()
    if(ready)
        call_ext(NETDM_DLL, "netdm_shutdown")()
    ready = FALSE
    connected = FALSE
    clear_session()

/datum/netdm_bridge/proc/clear_session()
    owner_fence = null
    stream_id = null
    command_sequence = 0
    handshake_request_id = null
    handshake_minor = 0
    reset_request_id = null
    receipt_cursor = framed ? "0" : 0
    receipt_pending = FALSE
    receipt_request_id = null

/// V1: call after pump observes a connection. A reconnect requires a new
/// handshake followed by a full export of current world facts.
/datum/netdm_bridge/proc/negotiate(server_id, round_epoch)
    if(!framed || !connected || owner_fence || handshake_request_id)
        return null
    handshake_minor = wire_protocol_minor()
    return request(list("op" = "hello", "protocolMajor" = NETDM_IPC_PROTOCOL_MAJOR,
        "protocolMinor" = handshake_minor, "serverId" = server_id, "roundEpoch" = round_epoch))

/// The wire minor is generated from the contract; only an explicit development override may ask for framed 1.0.
/datum/netdm_bridge/proc/wire_protocol_minor()
    // Missing env or any other value keeps the contract version.
    if(world.GetConfig("env", "NETDM_IPC_PROTOCOL_MINOR") == "0")
        // Explicit opt-in for the developer stand; the field is still sent, never inferred from absence.
        return 0
    return protocol_minor
/datum/netdm_bridge/proc/recover_session(reason)
    clear_session()
    if(framed)
        connected = FALSE
        call_ext(NETDM_DLL, "netdm_reconnect")()
    on_resync_required(reason)

/// Send an associative JSON object; returns the pipe command id on successful
/// SHIM QUEUE acceptance (not Host acceptance or physical delivery).
/datum/netdm_bridge/proc/request(list/fields)
    if(!ready || !islist(fields))
        return null
    var/op = fields["op"]
    if(framed && op != "hello")
        if(!owner_fence || reset_request_id)
            return null
        if(command_sequence >= 16000000)
            recover_session("sequence_budget")
            return null
        fields["streamId"] = stream_id
        fields["ownerFence"] = owner_fence
        fields["commandSequence"] = num2text(command_sequence + 1, 16)
    serial = (serial % 16000000) + 1
    var/id = "dm-[serial]"
    fields["id"] = id
    var/result = call_ext(NETDM_DLL, "netdm_send")(json_encode(fields))
    if(result != "1")
        return null
    if(framed)
        if(op == "hello")
            handshake_request_id = id
            session_deadline = world.time + 50
        else
            command_sequence++
            if(op == "game_reset" || op == "snapshot_ready")
                reset_request_id = id
                receipt_pending = FALSE
                receipt_request_id = null
                session_deadline = world.time + 50
    return id

// The staged snapshot/service/delivery procs, the research family, the MOLOT
// netrun family and the legacy game_*/packet_* slots live in
// netdm_bridge_ops.g.dm, generated from contracts/ipc-1.2.json. Nothing below
// this line is generated: it is the hand-written transport core (handshake,
// receipts poll, pump, callbacks).

/// Request a bounded page using the cursor last processed in DM.
/// One poll in flight, preventing accidental buildup when the server is slow.
/datum/netdm_bridge/proc/request_receipts(limit = 64)
    if(!ready || receipt_pending)
        return null
    var/cursor = receipt_cursor
    if(framed && !istext(cursor))
        cursor = "0"
    var/list/q = list("op" = "packet_receipts",
        "afterSequence" = cursor, "limit" = min(max(limit, 1), framed ? 32 : 256))
    if(stream_id)
        q["streamId"] = stream_id
    var/id = request(q)
    if(id)
        receipt_pending = TRUE
        receipt_request_id = id
        receipt_deadline = world.time + 50
    return id

/// Invoke from an SS13 subsystem at a bounded interval (e.g. every tick).
/// Returns Host responses to the game subsystem; none of these are blocking.
/// Never silently treat disconnection/gap/unknown result as delivered.
/datum/netdm_bridge/proc/pump(max_messages = 32)
    var/list/results = list()
    if(!ready)
        return results
    var/list/status = json_decode(call_ext(NETDM_DLL, "netdm_status")())
    if(islist(status) && status["lostResponses"] > last_lost_responses)
        last_lost_responses = status["lostResponses"]
        recover_session("native_mailbox_overflow")
        if(framed)
            return results
    if((handshake_request_id || reset_request_id) && world.time >= session_deadline)
        recover_session("session_timeout")
        return results
    if(receipt_pending && world.time >= receipt_deadline)
        receipt_pending = FALSE
        receipt_request_id = null
        on_resync_required("receipt_timeout")
    var/bytes = 0
    for(var/i = 1, i <= min(max(max_messages, 1), 256), i++)
        // A single frame is at most 48 KiB. Leave room for the next one.
        if(framed && bytes >= 16 * 1024)
            break
        var/raw = call_ext(NETDM_DLL, "netdm_poll")()
        if(!length(raw))
            break
        bytes += length(raw)
        var/list/message = json_decode(raw)
        if(!islist(message))
            continue
        if(message["bridge"] == "disconnected")
            connected = FALSE
            clear_session()
            if(framed)
                results.Cut()
            on_connection_lost()
        else if(message["bridge"] == "connected")
            connected = TRUE
            clear_session()

        if(reset_request_id && !message["bridge"] && message["id"] != reset_request_id)
            dropped++
            last_dropped = copytext(raw, 1, 240)
            continue
        var/hello_reply = handshake_request_id && message["id"] == handshake_request_id
        if(hello_reply)
            handshake_request_id = null
            var/list/session = message["session"]
            if(message["ok"] && islist(session) && session["protocolMajor"] == NETDM_IPC_PROTOCOL_MAJOR && session["protocolMinor"] == handshake_minor)
                owner_fence = session["ownerFence"]
                stream_id = message["streamId"]
        if(reset_request_id && message["id"] == reset_request_id)
            reset_request_id = null
            if(message["ok"] && message["streamId"])
                stream_id = message["streamId"]
                receipt_cursor = "0"
        var/expected_poll = receipt_request_id && message["id"] == receipt_request_id
        if(expected_poll)
            receipt_pending = FALSE
            receipt_request_id = null
        var/current_stream = owner_fence && stream_id && (message["error"] == "stream_changed" || stream_id == message["streamId"])
        if(framed && !message["bridge"] && !hello_reply && !current_stream)
            dropped++
            last_dropped = copytext(raw, 1, 240)
            continue
        if(framed && (message["error"] in list("stream_changed", "sequence_mismatch", "owner_required", "invalid_json")))
            recover_session(message["error"])
            return list()
        var/list/submission = message["submission"]
        if(islist(submission))
            stream_id = submission["streamId"]
            on_packet_submitted(submission)
        var/list/page = message["receiptPage"]
        if(islist(page) && expected_poll)
            var/new_stream = page["streamId"]
            if(stream_id && stream_id != new_stream)
                on_resync_required("stream_changed")
                receipt_cursor = 0
            stream_id = new_stream
            if(page["gap"])
                if(framed)
                    recover_session("receipt_gap")
                    return list()
                on_resync_required("receipt_gap")
            else
                var/list/items = page["receipts"]
                if(islist(items))
                    for(var/list/receipt in items)
                        on_packet_receipt(receipt)
                receipt_cursor = page["nextSequence"]
        if(message["error"] == "stream_changed")
            on_resync_required("stream_changed")
            receipt_pending = FALSE
            stream_id = null
            receipt_cursor = 0
        results += list(message)
    return results

/// Override these callbacks in the project adapter. Never execute a game
/// action solely because a transport receipt says 'delivered': it is a
/// simulated final hop, not an application-level ACK from the target.
/datum/netdm_bridge/proc/on_packet_submitted(list/submission)
    return

/datum/netdm_bridge/proc/on_packet_receipt(list/receipt)
    return

/datum/netdm_bridge/proc/on_connection_lost()
    return

/datum/netdm_bridge/proc/on_resync_required(reason)
    return
