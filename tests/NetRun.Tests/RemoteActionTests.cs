using NetRun.Core;
using static NetRun.Tests.Harness;

namespace NetRun.Tests;

/// <summary>
/// A remote action whose authoritative change happens somewhere else. The transport is a fake, so the
/// test controls exactly what admission says and what the target later reports.
/// </summary>
internal sealed class RemoteProbeAction(string id = "remote.probe", int computeCost = 2) : IRemoteGameAction
{
    public ActionDescriptor Descriptor { get; } = new(id, 1, ActionKind.Command, ActionCategory.Connectivity,
        CapabilityCategory.Control, "remote.probe", computeCost, 0, 500, 6, "Удалённое действие",
        "Отправляет команду через транспорт и ждёт подтверждения цели.", ServiceKey: "machine.door");

    public string ContentDigest => "remote.probe";

    public ActionValidation Validate(in ActionContext context, INetRunWorldReader world) => ActionValidation.Pass;

    public ActionExecution Commit(in ActionContext context, INetRunMutationScope scope) =>
        new(ActionStatus.Rejected, "remote_only");

    public RemoteDispatch Dispatch(in ActionContext context, INetRunDispatchScope scope) =>
        scope.Send("machine.door", "door.a", "set_state", "k", "{\"press\":\"p\",\"state\":\"open\"}");
}

/// <summary>Records what was sent and answers with a scripted admission outcome.</summary>
internal sealed class FakeTransport(ActionStatus admission = ActionStatus.Accepted,
    bool transportOwnsCompletion = false) : INetRunTransport
{
    public int Sends { get; private set; }

    public string? LastArguments { get; private set; }

    public RemoteDispatch Send(in ActionContext context, string serviceType, string instance, string command,
        string idempotencyKey, string argumentsJson)
    {
        Sends++;
        LastArguments = argumentsJson;
        return admission == ActionStatus.Accepted
            ? new RemoteDispatch(ActionStatus.Accepted, TransportOwnsCompletion: transportOwnsCompletion)
            : RemoteDispatch.Rejected(admission, admission.ToString());
    }
}

internal static class RemoteActionTests
{
    public static void Run()
    {
        Section("remote actions");
        var clock = new ManualSimulationClock();
        var runtime = new NetRunRuntime(clock);
        var deck = runtime.RegisterHost(new HostDefinition("deck.1", HostClass.Cyberdeck,
            Compute: new ComputeComponent(50, 10), Memory: new MemoryComponent(4))).Host!;
        var door = runtime.RegisterHost(new HostDefinition("door.1", HostClass.Terminal,
            Compute: new ComputeComponent(2, 1),
            Services: new ServicesComponent(new Dictionary<string, string> { ["machine.door"] = "door.a" }))).Host!;
        var actor = runtime.NewPrincipal();
        runtime.Authority.Grant(actor, deck.Id, CapabilityCategory.Execution, null, 120_000, GrantSource.Granted, PrincipalId.None);
        runtime.Authority.Grant(actor, door.Id, CapabilityCategory.Control, "machine.door", 120_000,
            GrantSource.Granted, PrincipalId.None);

        var action = new RemoteProbeAction();
        runtime.Actions.Register(action);

        // Without a transport the domain refuses instead of pretending the command was sent.
        var noTransport = runtime.Actions.Execute(Request(actor, deck.Id, door.Id, "rt-0"), action);
        Equal(ActionStatus.InvalidState, noTransport.Status, "a remote action without a transport does not commit");

        var accepted = new FakeTransport();
        runtime.Actions.AttachTransport(accepted);
        var bufferBefore = runtime.Resources.Snapshot(deck.Id)!.BufferMilliCu;

        var sent = runtime.Actions.Execute(Request(actor, deck.Id, door.Id, "rt-1"), action);
        Equal(ActionStatus.Accepted, sent.Status, "admission is reported as accepted, not as committed");
        Equal(1, accepted.Sends, "the command reached the transport once");
        Check(accepted.LastArguments!.Contains("\"state\":\"open\"", StringComparison.Ordinal),
            "the transport received the arguments of the action");
        Equal(bufferBefore - 2_000L, runtime.Resources.Snapshot(deck.Id)!.BufferMilliCu,
            "the compute of an accepted remote action is spent");
        Equal(ActionStatus.Accepted, runtime.Actions.Operation(sent.OperationId)!.Status,
            "the operation stays accepted until the target answers");

        // Acceptance is not execution: the target's report finishes the operation.
        var completed = runtime.Actions.Complete(sent.OperationId, ActionStatus.Committed);
        Equal(ActionStatus.Committed, completed.Status, "the target's confirmation commits the operation");
        Equal(ActionStatus.Committed, runtime.Actions.Operation(sent.OperationId)!.Status,
            "the operation reports its final state");
        Equal(ActionStatus.InvalidState,
            runtime.Actions.Complete(sent.OperationId, ActionStatus.Committed).Status,
            "a second confirmation of the same operation changes nothing");

        // The cooldown started at dispatch, so a second attempt inside it is refused.
        Equal(ActionStatus.Cooldown, runtime.Actions.Execute(Request(actor, deck.Id, door.Id, "rt-2"), action).Status,
            "the cooldown of a remote action starts at dispatch");
        clock.Advance(501);

        // A refused admission releases the reserve: nothing was sent, nothing is spent.
        var refusing = new FakeTransport(ActionStatus.Forbidden);
        runtime.Actions.AttachTransport(refusing);
        var beforeRefusal = runtime.Resources.Snapshot(deck.Id)!.BufferMilliCu;
        var refused = runtime.Actions.Execute(Request(actor, deck.Id, door.Id, "rt-3"), action);
        Equal(ActionStatus.Forbidden, refused.Status, "a refused admission is reported as such");
        Equal(beforeRefusal, runtime.Resources.Snapshot(deck.Id)!.BufferMilliCu,
            "a refused admission returns the reserved compute");

        // An answer that never arrives becomes an unknown outcome and is never repeated.
        runtime.Actions.AttachTransport(accepted);
        clock.Advance(1_000);
        var pending = runtime.Actions.Execute(Request(actor, deck.Id, door.Id, "rt-4"), action);
        Equal(ActionStatus.Accepted, pending.Status, "the operation is dispatched");
        clock.Advance(31_000);
        var tick = runtime.Tick();
        Check(tick.ExpiredOperations >= 1, "the tick expires the unanswered remote operation");
        Equal(ActionStatus.UnknownOutcome, runtime.Actions.Operation(pending.OperationId)!.Status,
            "a lost answer is an unknown outcome, not a success and not a repeat");

        // The real door action refuses to commit locally: only the door's own handler may move it.
        var doorAction = runtime.Actions.GetAction("device.door.open")!;
        clock.Advance(2_000);
        var doorSent = runtime.Actions.Execute(Request(actor, deck.Id, door.Id, "rt-door-1"), doorAction);
        Equal(ActionStatus.Accepted, doorSent.Status, "the door action is dispatched over the transport");
        Equal("{\"state\":\"open\"}", accepted.LastArguments!,
            "the door sends the requested motion through its own service contract");

        // A host that publishes no door service cannot be a door target.
        var bare = runtime.RegisterHost(new HostDefinition("bare.1", HostClass.Terminal,
            Compute: new ComputeComponent(1, 1))).Host!;
        runtime.Authority.Grant(actor, bare.Id, CapabilityCategory.Control, "machine.door", 120_000,
            GrantSource.Granted, PrincipalId.None);
        Equal(ActionStatus.InvalidState, runtime.Actions.Execute(Request(actor, deck.Id, bare.Id, "rt-door-2"), doorAction).Status,
            "a host without the service is refused before anything is sent");

        // A revocation releases prepared work. The transport still decides an in-flight outcome.
        clock.Advance(1_000);
        var revocable = runtime.Actions.Execute(Request(actor, deck.Id, door.Id, "rt-rev-1"), action);
        Equal(ActionStatus.Accepted, revocable.Status, "the operation to be revoked is dispatched");
        var extraGrant = runtime.Authority.Grant(actor, door.Id, CapabilityCategory.Control, null, 120_000,
            GrantSource.Granted, PrincipalId.None);
        Check(extraGrant.Allowed, "a grant is issued for the revocation test");
        Equal(AuthorizationStatus.Revoked, runtime.Authority.Revoke(extraGrant.Token.Grant),
            "the grant is revoked");
        Equal(ActionStatus.Accepted, runtime.Actions.Operation(revocable.OperationId)!.Status,
            "the dispatched command stays pending until the transport reports whether it reached DM");
        Equal(ActionStatus.Cancelled,
            runtime.Actions.Complete(revocable.OperationId, ActionStatus.Cancelled, "access_revoked").Status,
            "the transport reports cancellation if the command did not reach DM");

        // The prepared half of the same rule: the hold returns and the operation never commits.
        clock.Advance(1_000);
        runtime.Authority.Grant(actor, door.Id, CapabilityCategory.Control, "machine.door", 120_000,
            GrantSource.Granted, PrincipalId.None);
        var held = runtime.Actions.Prepare(Request(actor, deck.Id, door.Id, "rt-rev-2"), action);
        Check(held.Succeeded, "a prepared operation is held before the revocation");
        var heldBuffer = runtime.Resources.Snapshot(deck.Id)!.BufferMilliCu;
        var revokingGrant = runtime.Authority.Grant(actor, door.Id, CapabilityCategory.Control, null, 120_000,
            GrantSource.Granted, PrincipalId.None);
        Check(revokingGrant.Token.Grant != held.Prepared!.Token.Grant, "the other grant shares the target but not the token");
        runtime.Authority.Revoke(revokingGrant.Token.Grant);
        Equal(ActionStatus.Prepared, runtime.Actions.Operation(held.OperationId)!.Status,
            "an unrelated grant on the same target cannot cancel the preparation");
        Equal(heldBuffer, runtime.Resources.Snapshot(deck.Id)!.BufferMilliCu,
            "the preparation keeps its holds when an unused grant is revoked");
        runtime.Authority.Revoke(held.Prepared.Token.Grant);
        Equal(ActionStatus.Cancelled, runtime.Actions.Operation(held.OperationId)!.Status,
            "the prepared operation is cancelled by the revocation");
        Check(runtime.Resources.Snapshot(deck.Id)!.BufferMilliCu >= heldBuffer,
            "the cancelled operation released its hold");

        var small = new ActionPipeline(clock, runtime.Hosts, runtime.Resources, runtime.Authority,
            new ActionPipelineOptions(MaxOperations: 2, MaxRetiredIdempotencyKeys: 1));
        small.Register(action);
        var inspect = new InspectAction();
        small.Register(inspect);
        runtime.Authority.Grant(actor, deck.Id, CapabilityCategory.Read, null, 120_000, GrantSource.Granted, PrincipalId.None);
        small.AttachTransport(new FakeTransport(transportOwnsCompletion: true));
        var late = small.Execute(Request(actor, deck.Id, door.Id, "late-ack"), action);
        Equal(ActionStatus.Accepted, late.Status, "the transport owns the lifetime of the routed operation");
        clock.Advance(31_000);
        Equal(0, small.ExpireRemote(clock.NowMilliseconds), "the local deadline cannot expire a routed operation");
        for (var index = 0; index < 8; index++)
            Equal(ActionStatus.Committed, small.Execute(Request(actor, deck.Id, deck.Id, $"history-{index}"), inspect).Status,
                "the action history keeps accepting new work after filling");
        Equal(ActionStatus.Duplicate, small.Execute(Request(actor, deck.Id, deck.Id, "history-7"), inspect).Status,
            "the last committed operation is still deduplicated");
        Equal(ActionStatus.UnknownOutcome, small.Execute(Request(actor, deck.Id, deck.Id, "history-6"), inspect).Status,
            "a retired key is not repeated while retained");
        Equal(ActionStatus.Committed, small.Complete(late.OperationId, ActionStatus.Committed, result: "late").Status,
            "history rollover preserves correlation for a late result");
        Equal(late.OperationId, small.Recent(1)[0].OperationId, "a late confirmation is surfaced as the newest update");
        Equal(ActionStatus.Committed, small.Execute(Request(actor, deck.Id, deck.Id, "next-after-late"), inspect).Status,
            "work continues after delivering the late result");
        Check(small.Operation(late.OperationId) is { Status: ActionStatus.Committed, Result: "late" },
            "the newest confirmation survives the next rollover");

        // D-033 session boundary: cleanup cancels prepared work of one operator session only.
        var sessions = new ActionPipeline(clock, runtime.Hosts, runtime.Resources, runtime.Authority);
        sessions.Register(action);
        clock.Advance(501);
        var sessionTen = sessions.Prepare(new ActionRequest(actor, deck.Id, door.Id, EntityId.None, ProcessId.None,
            CorrelationId.None, "session-ten", OperatorSession: 10), action);
        Check(sessionTen.Succeeded, "session ten prepared work");
        clock.Advance(501);
        var sessionEleven = sessions.Prepare(new ActionRequest(actor, deck.Id, door.Id, EntityId.None, ProcessId.None,
            CorrelationId.None, "session-eleven", OperatorSession: 11), action);
        Check(sessionEleven.Succeeded, "session eleven prepared work");
        Equal(1, sessions.CancelSession(actor, 10, "operator_session_ended"),
            "session cleanup cancels only its own prepared work");
        Equal(ActionStatus.Cancelled, sessions.Operation(sessionTen.OperationId)!.Status,
            "session ten work is cancelled");
        Equal(ActionStatus.Prepared, sessions.Operation(sessionEleven.OperationId)!.Status,
            "another session of the same principal keeps its prepared work");
    }

    private static ActionRequest Request(PrincipalId actor, HostId executionHost, HostId targetHost, string key) =>
        new(actor, executionHost, targetHost, EntityId.None, ProcessId.None, CorrelationId.None, key);
}
