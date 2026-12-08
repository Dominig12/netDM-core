using System.Globalization;
using System.Text.Json;
using NetRun.Core;

namespace NetRun.Content;

/// <summary>Sets a gas pump's state through the authenticated game service.</summary>
public sealed class RemotePumpAction(bool enabled) : IRemoteGameAction
{
    public const string Enable = "device.pump.enable";
    public const string Disable = "device.pump.disable";
    public const string ServiceType = "atmos.pump";
    public const string Command = "set_pump_power";

    public ActionDescriptor Descriptor { get; } = new(
        enabled ? Enable : Disable, 1, ActionKind.Command, ActionCategory.Connectivity,
        CapabilityCategory.Control, ServiceType, ComputeCost: 2, MemoryCost: 1, CooldownMilliseconds: 2_000,
        RangeHops: 8, DisplayName: enabled ? "Включить насос" : "Выключить насос",
        Documentation: "Меняет состояние газового насоса. Требуется атмосферный доступ.",
        ServiceKey: ServiceType);

    public string ContentDigest => enabled ? Enable : Disable;

    public ActionValidation Validate(in ActionContext context, INetRunWorldReader world)
    {
        if (world.Host(context.TargetHost) is not { } host)
            return new ActionValidation(ActionStatus.TargetDestroyed, "unknown_host");
        if (!host.Available)
            return new ActionValidation(ActionStatus.HostUnavailable, "target_offline");
        return host.Services?.TryInstance(ServiceType, out _) == true
            ? ActionValidation.Pass
            : new ActionValidation(ActionStatus.InvalidState, "no_pump_service");
    }

    public ActionExecution Commit(in ActionContext context, INetRunMutationScope scope) =>
        new(ActionStatus.Rejected, "remote_only");

    public RemoteDispatch Dispatch(in ActionContext context, INetRunDispatchScope scope)
    {
        if (scope.TargetHostSnapshot?.Services is not { } services || !services.TryInstance(ServiceType, out var instance))
            return RemoteDispatch.Rejected(ActionStatus.InvalidState, "no_pump_service");
        return scope.Send(ServiceType, instance, Command,
            string.Create(CultureInfo.InvariantCulture, $"nr-{context.OperationId.Value}"),
            JsonSerializer.Serialize(new { enabled }));
    }
}
