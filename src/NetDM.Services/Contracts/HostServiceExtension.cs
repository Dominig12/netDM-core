using System.Text.Json;

namespace NetDM.Services;

/// <summary>
/// A handler for commands that have completed the route to a Host-provided service endpoint. Registration
/// supplies both the service type and the dispatch implementation, preventing different lists from drifting
/// apart. The handler receives the transport through <see cref="IGameNetwork"/> so a content service can
/// implement it without referencing the Host process, and the optional side effect is committed only after
/// the result has been acknowledged by the service runtime.
/// </summary>
public interface IHostServiceExtension
{
    string ServiceType { get; }

    /// <summary>Commands implemented by this extension. Null means the entire service.</summary>
    IReadOnlyList<string>? Commands => null;

    JsonElement Answer(IGameNetwork game, IGameSession session, HostCommand command, out Action? onAccepted);
}
