using System.Buffers.Binary;
using NetDM.Core.Contracts;

namespace NetDM.Host.Transport;

/// <summary>Length-prefixed JSON frames with a hard body ceiling from the IPC contract.</summary>
internal sealed class IpcFrames(Stream stream)
{
    public const int MaxBodyBytes = IpcV2Contract.MaxFrameBytes;
    private readonly byte[] _header = new byte[4];

    public async ValueTask<byte[]?> ReadAsync(CancellationToken cancellationToken)
    {
        if (await stream.ReadAsync(_header.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) == 0)
            return null;
        await stream.ReadExactlyAsync(_header.AsMemory(1), cancellationToken).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadUInt32BigEndian(_header);
        if (size is 0 or > MaxBodyBytes)
            throw new InvalidDataException("Invalid IPC frame length.");
        var body = new byte[size];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return body;
    }

    public async ValueTask WriteAsync(byte[] body, CancellationToken cancellationToken)
    {
        if (body.Length is 0 or > MaxBodyBytes)
            throw new InvalidDataException("Invalid IPC frame length.");
        var frame = new byte[body.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)body.Length);
        body.CopyTo(frame, 4);
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
    }
}
