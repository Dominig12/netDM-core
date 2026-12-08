// Golden checks for the real generated DM IPC codec (NET-007).
// The DME includes the bridge first, then redirects generated `request(...)` calls to golden_capture,
// then includes the real generated operations. No product code is modified for the test.
proc/golden_capture(list/fields)
	world.log << "GOLDEN_DM_FRAME [json_encode(fields)]"
	return "1"

proc/golden_exercise()
	var/datum/netdm_bridge/v1/staged/bridge = new
	bridge.endpoint_attach("golden-door", 26, "2")
	bridge.service_register("golden-door", 26, "door.golden", "machine.door", "machine.door_state", 1)
	bridge.invoke_effect("effect-console", 1, "effect-door", "set_state", "effect-1", list("press" = "golden-press", "state" = "open"), 100, 60)

#ifdef NETDM_GOLDEN_GAME
	bridge.netrun("netrun_presence", list("principal" = "golden-op", "endpoint" = "golden-door", "generation" = 26, "session" = 1, "action" = "enter", "host" = 5))
	bridge.netrun("netrun_presence", list("principal" = "golden-op", "endpoint" = "golden-door", "generation" = 26, "session" = 1, "action" = "leave"))
	bridge.netrun("netrun_execute", list("principal" = "nrtester", "endpoint" = "nr-op", "generation" = 1, "session" = 1,
		"operator" = 1, "action" = "device.door.open", "target" = 6, "doorAccess" = 1, "intent" = 102))
	bridge.netrun("netrun_program", list("principal" = "nrtester", "endpoint" = "nr-op", "generation" = 1, "session" = 1,
		"preset" = "close", "target" = 6, "doorAccess" = 1, "intent" = 103))

	if(!isnull(bridge.netrun("not_netrun", list())))
		world.log << "GOLDEN_DM_FAIL family guard accepted an unknown operation"
		return
#endif

	world.log << "GOLDEN_DM_DONE"

/world
	fps = 20

/world/New()
	..()
	world.log = file("golden.log")
	spawn(0)
		golden_exercise()
		shutdown()
