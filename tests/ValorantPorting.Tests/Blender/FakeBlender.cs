using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ValorantPorting.Tests.Blender;

/// <summary>A local UDP server that answers like the add-on's server.py (docs/developer/protocol.md).</summary>
public sealed class FakeBlender : IDisposable
{
    public enum Receipt { Accept, Reject, WrongDigest }

    private readonly UdpClient _server = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly CancellationTokenSource _stop = new();
    private readonly List<byte> _message = [];
    private readonly Task _loop;

    public FakeBlender(Receipt receipt = Receipt.Accept, string? info = null)
    {
        ReceiptMode = receipt;
        Info = info;
        _loop = Task.Run(Loop);
    }

    public int Port => ((IPEndPoint)_server.Client.LocalEndPoint!).Port;
    public Receipt ReceiptMode { get; }
    /// <summary>The JSON answered to "VP1:info", or null to stay silent like an add-on that predates it.</summary>
    public string? Info { get; }
    public List<string> Queries { get; } = [];
    public List<int> PacketSizes { get; } = [];
    public TaskCompletionSource<string> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task Loop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var packet = await _server.ReceiveAsync(_stop.Token);
                var bytes = packet.Buffer;
                var text = Encoding.UTF8.GetString(bytes);
                if (text == "Ping")
                    await Reply("Ping", packet.RemoteEndPoint);
                else if (text.StartsWith("\0VP1:", StringComparison.Ordinal))
                {
                    lock (Queries) Queries.Add(text[5..]);
                    if (Info != null) await Reply(Info, packet.RemoteEndPoint);
                }
                else if (text.StartsWith("MessageFinished:", StringComparison.Ordinal))
                {
                    var body = _message.ToArray();
                    _message.Clear();
                    var digest = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
                    var accepted = text == "MessageFinished:" + digest;
                    await Reply(ReceiptMode switch
                    {
                        Receipt.Accept when accepted => "Received:" + digest,
                        Receipt.WrongDigest => "Received:" + new string('0', 64),
                        _ => "Rejected"
                    }, packet.RemoteEndPoint);
                    Received.TrySetResult(Encoding.UTF8.GetString(body));
                }
                else
                {
                    PacketSizes.Add(bytes.Length);
                    _message.AddRange(bytes);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private Task Reply(string text, IPEndPoint to) => _server.SendAsync(Encoding.UTF8.GetBytes(text), to).AsTask();

    /// <summary>A loopback port nobody listens on.</summary>
    public static int ClosedPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _server.Dispose();
        try { _loop.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
    }
}
