using System.IO.Pipes;
using System.Net.Sockets;

namespace Klipper.App.Services;

internal static class MpvIpcTransport
{
    public static async Task<Stream> ConnectAsync(string endpoint, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) return await ConnectUnixSocketAsync(endpoint, cancellationToken);
        var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(cancellationToken);
            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    private static async Task<Stream> ConnectUnixSocketAsync(string path, CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
