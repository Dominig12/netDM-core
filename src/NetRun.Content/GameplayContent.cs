namespace NetRun.Content;

/// <summary>
/// The gameplay content of a round, composed once by the composition root: the device shell and its
/// programs, the network space (knowledge, presence, intrusion, life) and the diagnostics/query services
/// the Host answers on a device's behalf. Every service is an instance with its own state; nothing here is
/// static, so a Host process can own exactly one content aggregate and a test can own another.
/// </summary>
public sealed class GameplayContent
{
    /// <param name="writeTiming">
    /// Optional measurement sink for durable writes of the shell-programs file (P10 telemetry). The
    /// composition root supplies one so observability stays in NetRun.Observability instead of content.
    /// </param>
    public GameplayContent(Action<long, bool>? writeTiming = null)
    {
        Query = new QueryContent();
        NetworkSpace = new NetworkSpaceService();
        ShellPrograms = new ShellPrograms(NetworkSpace, writeTiming);
        Shell = new ShellCommandService(ShellPrograms, NetworkSpace);
        Diagnostics = new DiagnosticsContent();
    }

    public DiagnosticsContent Diagnostics { get; }

    public QueryContent Query { get; }

    /// <summary>network.shell: runs lines, scripts and the programs that outlive their request.</summary>
    public ShellCommandService Shell { get; }

    /// <summary>Programs of the device shell (§14.6): a content frontend with its own persistence.</summary>
    public ShellPrograms ShellPrograms { get; }

    /// <summary>Network space (P12): operator knowledge, presence, intrusion and the network population.</summary>
    public NetworkSpaceService NetworkSpace { get; }
}
