using System.Collections.Frozen;
using System.Text.Json;
using NetDM.Services;

namespace NetRun.Content;

public sealed partial class NetworkSpaceService
{
    /// <summary>Everything one network-space command may read, captured by the shell frontend that received it.</summary>
    private readonly record struct CommandContext(IGameNetwork Game, IGameSession Session,
        HostCommand Request, JsonElement Arguments, long Now)
    {
        /// <summary>The shell frontend that dispatched this command; <c>act</c> runs its line through it.</summary>
        internal ShellCommandService Shell { get; init; } = null!;
    }

    // Some commands stage an effect for the existing Host acknowledgement path.
    private delegate JsonElement SpaceCommand(CommandContext context, out Action? applied);
    private readonly FrozenDictionary<string, SpaceCommand> Commands;

    public NetworkSpaceService()
    {
        Commands = CreateCommands();
    }

    private FrozenDictionary<string, SpaceCommand> CreateCommands()
    {
        var commands = new Dictionary<string, SpaceCommand>(StringComparer.Ordinal);
        RegisterSpaceCommands(commands);
        RegisterIntrusionCommands(commands);
        RegisterLifeCommands(commands);
        return commands.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private SpaceCommand Reply(Func<CommandContext, JsonElement> handler) =>
        (CommandContext context, out Action? applied) =>
        {
            applied = null;
            EnsureLifeSession(context.Session.Packets.ReceiptStreamId);
            return handler(context);
        };

    internal bool TryAnswer(IGameNetwork game, IGameSession session, ShellCommandService shell, HostCommand command,
        JsonElement arguments, out JsonElement reply, out Action? applied)
    {
        if (!Commands.TryGetValue(command.Command, out var handler))
        {
            reply = default;
            applied = null;
            return false;
        }
        reply = handler(new(game, session, command, arguments, Environment.TickCount64) { Shell = shell }, out applied);
        return true;
    }
}
