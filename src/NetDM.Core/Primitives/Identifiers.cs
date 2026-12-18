namespace NetDM.Core;

public readonly record struct NodeId(ulong Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct InterfaceId(ulong Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct LinkId(ulong Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct ServiceId(ulong Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct RequestId(ulong Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct HostEpoch(ulong Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct RoundEpoch(ulong Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct TopologyVersion(ulong Value)
{
    public override string ToString() => Value.ToString();
}
