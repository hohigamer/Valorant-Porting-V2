using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.IO;
using System.Security.Cryptography;

namespace ValorantPorting.Services.Export;

// Local Blender transport (protocol: docs/developer/protocol.md).
public static class SocketServiceBase
{
    private const string MessageFinished = "MessageFinished";
    private const int PingTimeoutMs = 1000;

    // True when something answers "Ping" on the given local port.
    public static bool Ping(int port)
    {
        using var client = new UdpClient();
        client.Client.ReceiveTimeout = PingTimeoutMs;
        try
        {
            client.Connect(IPAddress.Loopback, port);
            client.Send(Encoding.UTF8.GetBytes(Globals.UDPClient_Ping));
            var remote = new IPEndPoint(IPAddress.Any, 0);
            var response = client.Receive(ref remote);
            return Encoding.UTF8.GetString(response) == Globals.UDPClient_Ping;
        }
        catch (SocketException)
        {
            // timeout, or "connection reset" when nothing listens on the port
            return false;
        }
    }

    public static void SendMessage(int port, string message, bool requireReceipt = false)
    {
        using var client = new UdpClient();
        client.Connect(IPAddress.Loopback, port);
        var bytes = Encoding.UTF8.GetBytes(message);
        // Blender answers from a background thread that waits while its main thread runs an operator
        client.Client.ReceiveTimeout = 15000;
        foreach (var chunk in bytes.Chunk(Globals.BUFFER_SIZE))
            client.Send(chunk);
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        client.Send(Encoding.ASCII.GetBytes(requireReceipt ? $"{MessageFinished}:{digest}" : MessageFinished));
        if (!requireReceipt) return;
        try
        {
            var remote = new IPEndPoint(IPAddress.Any, 0);
            var response = Encoding.ASCII.GetString(client.Receive(ref remote));
            if (response != $"Received:{digest}")
                throw new IOException("Blender rejected the export message. Try exporting again.");
        }
        catch (SocketException ex)
        {
            throw new IOException("Blender did not confirm receipt. Check the addon version and server, then try again.", ex);
        }
    }
}
