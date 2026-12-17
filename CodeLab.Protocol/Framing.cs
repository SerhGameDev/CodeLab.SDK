using System.Buffers.Binary;
namespace CodeLab.Protocol;

public static class Framing
{
    public const int MaxMessageSize = 1024 * 1024;
    public static async ValueTask<byte[]> ReadAsync(Stream stream, CancellationToken cancellation = default)
    {
        byte[] prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, cancellation).ConfigureAwait(false);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length == 0 || length > MaxMessageSize) throw new InvalidDataException("Недопустимый размер кадра.");
        byte[] payload = new byte[(int)length];
        await stream.ReadExactlyAsync(payload, cancellation).ConfigureAwait(false);
        return payload;
    }
    public static async ValueTask WriteAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken cancellation = default)
    {
        if (payload.Length == 0 || payload.Length > MaxMessageSize) throw new InvalidDataException("Недопустимый размер кадра.");
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)payload.Length);
        await stream.WriteAsync(prefix, cancellation).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellation).ConfigureAwait(false);
    }
}
