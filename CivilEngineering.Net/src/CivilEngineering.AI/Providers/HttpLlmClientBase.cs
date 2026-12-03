using System.Net.Http.Headers;
using System.Text.Json;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Providers;

/// <summary>Shared HTTP plumbing for the provider clients: request sending, error mapping and disposal.</summary>
public abstract class HttpLlmClientBase : ILlmClient, IDisposable
{
    private readonly bool _ownsHttp;

    /// <summary>Creates the base with an optional caller-owned <see cref="HttpClient"/>.</summary>
    protected HttpLlmClientBase(HttpClient? httpClient)
    {
        if (httpClient is null)
        {
            Http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            _ownsHttp = true;
        }
        else
        {
            Http = httpClient;
        }
    }

    /// <summary>The HTTP client used for requests.</summary>
    protected HttpClient Http { get; }

    /// <inheritdoc />
    public abstract string Provider { get; }

    /// <inheritdoc />
    public abstract string Model { get; }

    /// <inheritdoc />
    public abstract Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default);

    /// <inheritdoc />
    public abstract IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Adds provider authentication and custom headers to a request.</summary>
    protected abstract void ApplyHeaders(HttpRequestMessage request);

    /// <summary>Posts a JSON body and returns the response after checking the status code.</summary>
    protected async Task<HttpResponseMessage> PostJsonAsync(Uri uri, byte[] body, bool stream, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (stream) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        ApplyHeaders(request);
        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new LlmException(Provider, "HTTP request failed: " + ex.Message, inner: ex);
        }
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new LlmException(Provider, $"HTTP {status}: {ExtractErrorMessage(text)}", status, text);
        }
        return response;
    }

    /// <summary>Posts JSON and parses the response body into a detached document.</summary>
    protected async Task<JsonDocument> PostForJsonAsync(Uri uri, byte[] body, CancellationToken cancellationToken)
    {
        using var response = await PostJsonAsync(uri, body, stream: false, cancellationToken).ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            try
            {
                return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                throw new LlmException(Provider, "Response was not valid JSON.", (int)response.StatusCode, inner: ex);
            }
        }
    }

    /// <summary>Pulls a human readable message out of common provider error envelopes.</summary>
    protected static string ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "(empty body)";
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String) return err.GetString()!;
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                    return m.GetString()!;
            }
        }
        catch (JsonException)
        {
            // not JSON: fall through
        }
        return body.Length > 500 ? body[..500] : body;
    }

    /// <summary>Combines a base URL and a relative path without losing the base path.</summary>
    protected static Uri Combine(string baseUrl, string path) => new(baseUrl.TrimEnd('/') + "/" + path.TrimStart('/'));

    /// <summary>Releases the owned <see cref="HttpClient"/>.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Disposes managed resources.</summary>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing && _ownsHttp) Http.Dispose();
    }

    internal static int GetInt(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    internal static string? GetString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
