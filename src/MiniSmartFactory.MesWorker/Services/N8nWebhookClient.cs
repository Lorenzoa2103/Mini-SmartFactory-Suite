using System.Text;
using Microsoft.Extensions.Options;
using MiniSmartFactory.MesWorker.Options;

namespace MiniSmartFactory.MesWorker.Services;

/// <summary>
/// Client HTTP dedicato all'invio di eventi JSON verso un webhook n8n.
/// Se N8nWebhookUrl è vuoto, il client resta inattivo senza generare errori.
/// </summary>
public sealed class N8nWebhookClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly MesWorkerOptions _options;

    public N8nWebhookClient(IOptions<MesWorkerOptions> options)
    {
        _options = options.Value;

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        _httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, _options.N8nTimeoutSeconds))
        };
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.N8nWebhookUrl) &&
        Uri.TryCreate(_options.N8nWebhookUrl, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public async Task SendRawJsonAsync(string payloadJson, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("N8nWebhookUrl non configurato o non valido.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, _options.N8nWebhookUrl)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        };

        // Header opzionale per autenticare il webhook senza mettere segreti nell'URL o nei log.
        if (!string.IsNullOrWhiteSpace(_options.N8nWebhookToken))
        {
            request.Headers.Add("X-Webhook-Token", _options.N8nWebhookToken);
        }

        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}

