namespace Bazaar.Sdk.Transport;

/// <summary>Opens one connection to a Bazaar server. Replace it to run the client over another transport or a fake server.</summary>
public interface ISdkTransport
{
    /// <summary>Connects and returns the open connection.</summary>
    ValueTask<ISdkConnection> ConnectAsync(CancellationToken cancellationToken);
}

/// <summary>One open connection. Frames are whole wire frames; framing and close handling belong to the transport.</summary>
public interface ISdkConnection : IAsyncDisposable
{
    /// <summary>Sends one frame.</summary>
    ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken);

    /// <summary>Waits for the next frame, or for the close of the connection.</summary>
    ValueTask<SdkReceive> ReceiveAsync(CancellationToken cancellationToken);
}

/// <summary>A received frame, or the close of the connection with its WebSocket close code (0 when none was sent).</summary>
public readonly record struct SdkReceive(ReadOnlyMemory<byte> Frame, int? CloseCode)
{
    /// <summary>True when the connection closed.</summary>
    public bool IsClosed => CloseCode is not null;

    /// <summary>A data frame.</summary>
    public static SdkReceive Data(ReadOnlyMemory<byte> frame) => new(frame, null);

    /// <summary>The connection closed with <paramref name="code"/>.</summary>
    public static SdkReceive Closed(int code = 0) => new(default, code);
}
