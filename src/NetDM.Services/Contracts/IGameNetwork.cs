using System.Text.Json;
using NetDM.Core;

namespace NetDM.Services;

/// <summary>
/// The narrow transport surface a gameplay content service (device shell, network space, diagnostics,
/// queries) is allowed to see. It exists so <c>NetRun.Content</c> can answer commands and publish watch
/// state without referencing the Host process or the concrete transport type: the composition root passes
/// the live game network in, and the content only reads snapshots, captures a session and stages ordinary
/// publications through it. Nothing here bypasses the service runtime or the packet transport.
/// </summary>
public interface IGameNetwork
{
    /// <summary>The current simulation quantum of the game clock.</summary>
    long CurrentTick { get; }

    /// <summary>The identity of the runtime stream the current session belongs to.</summary>
    Guid StreamId { get; }

    /// <summary>The published shared-medium world: physical topology, radio cells and devices.</summary>
    SharedMediumSnapshot Snapshot { get; }

    /// <summary>Designed cables and bridges of the published map, with the nodes reported inactive.</summary>
    WiringReport Wiring { get; }

    /// <summary>The service runtime that owns services, deliveries and subscriptions.</summary>
    ServiceRuntime Services { get; }

    /// <summary>Bot behaviours a content service may seed the network population with.</summary>
    NetworkBotBehaviorRegistry BotBehaviors { get; }

    /// <summary>Captures the current topology/transport/services session as one coherent tuple.</summary>
    IGameSession CaptureSession();

    /// <summary>
    /// The world and wiring of one captured session, or null when a newer session replaced it. A content
    /// service checks this instead of mixing state from two runtimes.
    /// </summary>
    (SharedMediumSnapshot World, WiringReport Wiring)? CapturePowerState(IGameSession session);

    /// <summary>Accepts a publication on behalf of an endpoint; a watch answers only what was accepted.</summary>
    PublishResult Publish(EndpointKey producer, string instance, long producerSequence, JsonElement payload,
        int? timeoutTicks, PacketTrafficClass trafficClass);

    /// <summary>Starts routing for service packets created by the last operation.</summary>
    void DrainSubmissions();

    /// <summary>
    /// Terminal receipts of the most recent packets, newest first, each with both endpoints of the route it
    /// actually took. This is the source of the traffic layer on the map (§15.2, UI-003): a packet is drawn
    /// between nodes the transport used, never invented from a service call.
    /// </summary>
    PacketDeliveryReceipt[] RecentPackets(int limit);
}

/// <summary>
/// One captured game session: the medium, the packet transport and the service runtime belong together and
/// are replaced as one when the world resynchronizes. Content reads them, but changes nothing in the session
/// except through <see cref="IGameNetwork"/>.
/// </summary>
public interface IGameSession
{
    ServiceRuntime Services { get; }

    SharedMediumNetwork Medium { get; }

    RadioPacketTransport Packets { get; }
}
