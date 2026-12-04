using System.Net;
using System.Text;

namespace Shifter.Tests;

/// <summary>
/// An outside service that is not there. Every request made of it is kept,
/// word for word, and answered with whatever the test chose: what was sent
/// is the thing under test, and nothing leaves the machine to find out.
/// </summary>
public sealed class OutsideCalls : IHttpClientFactory
{
    public sealed record Call(Uri Url, string Body);

    public List<Call> Seen { get; } = [];

    /// <summary>The whole body the service answers with.</summary>
    public string Reply { get; set; } = "{}";

    public HttpClient CreateClient(string name) => new(new Handler(this));

    private sealed class Handler(OutsideCalls calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);

            lock (calls.Seen) calls.Seen.Add(new Call(request.RequestUri!, body));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(calls.Reply, Encoding.UTF8, "application/json"),
            };
        }
    }
}
