using System.Net;

namespace ValorantPorting.Tests;

/// <summary>An HTTP handler answered by the test, for both synchronous and asynchronous sends.</summary>
internal sealed class FakeHttp(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
{
    private int _requests;
    public int Requests => Volatile.Read(ref _requests);
    public List<Uri> Urls { get; } = [];

    public FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : this((request, _) => respond(request)) { }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        lock (Urls) Urls.Add(request.RequestUri!);
        cancellationToken.ThrowIfCancellationRequested();
        var response = respond(request, cancellationToken);
        response.RequestMessage = request;
        return response;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.Run(() => Send(request, cancellationToken), cancellationToken);

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status);
}
