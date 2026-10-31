using System.Net;

namespace FleaTrackr.App.Tests;

/// <summary>
/// A test HttpMessageHandler that answers GETs by URL path (e.g. "regular/items") with canned
/// responses and records every request. Lets us exercise <c>TarkovApiClient</c> - endpoint paths,
/// JSON mapping, conditional revalidation, and the 429 retry path - with no network. Responses
/// queued for a path are served in order; the last one repeats. Unknown paths get a 404.
/// </summary>
public sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private const string BaseUrl = "https://json.tarkov.dev/";

    private readonly Dictionary<string, Queue<Response>> _routes = new(StringComparer.Ordinal);

    private sealed record Response(HttpStatusCode Status, string Body, string? ETag);

    /// <summary>One received request: its path (relative to the API root) and any If-None-Match tag.</summary>
    public sealed record Request(string Path, string? IfNoneMatch);

    /// <summary>Every request received, in order.</summary>
    public List<Request> Requests { get; } = [];

    /// <summary>Paths of every request received, in order.</summary>
    public IEnumerable<string> Paths => Requests.Select(r => r.Path);

    /// <summary>Queues a response for <paramref name="path"/>.</summary>
    public StubHttpMessageHandler On(string path, string body, HttpStatusCode status = HttpStatusCode.OK, string? etag = null)
    {
        if (!_routes.TryGetValue(path, out Queue<Response>? queue)) _routes[path] = queue = new();
        queue.Enqueue(new Response(status, body, etag));
        return this;
    }

    /// <summary>Convenience: a 200 OK whose body is the API's <c>{"data": ...}</c> envelope around <paramref name="dataJson"/>.</summary>
    public StubHttpMessageHandler OnData(string path, string dataJson, string? etag = null) =>
        On(path, $"{{\"data\":{dataJson}}}", HttpStatusCode.OK, etag);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string url = request.RequestUri!.ToString();
        string path = url.StartsWith(BaseUrl, StringComparison.Ordinal) ? url[BaseUrl.Length..] : url;
        string? ifNoneMatch = request.Headers.TryGetValues("If-None-Match", out IEnumerable<string>? tags)
            ? tags.FirstOrDefault()
            : null;
        Requests.Add(new Request(path, ifNoneMatch));

        Response r = _routes.TryGetValue(path, out Queue<Response>? queue) && queue.Count > 0
            ? queue.Count > 1 ? queue.Dequeue() : queue.Peek()
            : new Response(HttpStatusCode.NotFound, """{"error":"Not found"}""", null);

        var response = new HttpResponseMessage(r.Status) { Content = new StringContent(r.Body) };
        if (r.ETag is not null) response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(r.ETag);
        return Task.FromResult(response);
    }
}
