using System.Net;
using System.Text;

namespace ClaudeCodeInstaller.Tests.TestHelpers;

internal sealed record RecordedHttpRequest(
    HttpMethod Method,
    string Url,
    string UserAgent);

/// <summary>
/// In-memory <see cref="HttpMessageHandler"/> for testing <see cref="Installers.DirectDownloadFallback"/>
/// without real network traffic.
/// </summary>
internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RecordedHttpRequest> _requests = [];

    public IReadOnlyList<RecordedHttpRequest> Requests
    {
        get
        {
            lock (_sync)
            {
                return _requests.ToList();
            }
        }
    }

    public StubHttpMessageHandler RegisterJson(string url, string jsonBody, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        lock (_sync)
        {
            _routes[url] = _ => new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            };
        }

        return this;
    }

    public StubHttpMessageHandler RegisterBytes(string url, byte[] payload, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        lock (_sync)
        {
            _routes[url] = _ =>
            {
                var content = new ByteArrayContent(payload);
                content.Headers.ContentLength = payload.Length;
                return new HttpResponseMessage(statusCode)
                {
                    Content = content
                };
            };
        }

        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string url = request.RequestUri?.ToString() ?? string.Empty;
        string userAgent = request.Headers.UserAgent.ToString();

        Func<HttpRequestMessage, HttpResponseMessage>? responder;
        lock (_sync)
        {
            _requests.Add(new RecordedHttpRequest(request.Method, url, userAgent));
            _routes.TryGetValue(url, out responder);
        }

        if (responder is null)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent($"Unregistered test URL: {url}")
            });
        }

        return Task.FromResult(responder(request));
    }
}
