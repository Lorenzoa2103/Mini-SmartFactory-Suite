using System.Net.Http;
using System.Net.Http.Json;
using MiniSmartFactory.Contracts.Erp;

namespace MiniSmartFactory.HmiWpf.Services;

/// <summary>
/// Verifica asincrona dello stato ONLINE/OFFLINE di ErpApi e n8n + azioni demo verso ErpApi.
/// </summary>
public sealed class ExternalHealthService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly string _erpBaseUrl;
    private readonly string _n8nBaseUrl;

    public ExternalHealthService(string erpBaseUrl, string n8nBaseUrl)
    {
        _erpBaseUrl = erpBaseUrl.TrimEnd('/');
        _n8nBaseUrl = n8nBaseUrl.TrimEnd('/');

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        _httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMilliseconds(1500)
        };
    }

    public bool IsN8nConfigured => !string.IsNullOrWhiteSpace(_n8nBaseUrl);

    public async Task<bool> CheckErpHealthAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_erpBaseUrl))
        {
            return false;
        }

        try
        {
            using var response = await _httpClient
                .GetAsync($"{_erpBaseUrl}/health", cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> CheckN8nHealthAsync(CancellationToken cancellationToken)
    {
        if (!IsN8nConfigured)
        {
            return false;
        }

        try
        {
            // Endpoint di health nativo di n8n (Docker)
            using var response = await _httpClient
                .GetAsync($"{_n8nBaseUrl}/healthz", cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ErpPendingOrderDto> CreateDemoErpOrderAsync(
        string? machineCode,
        int targetQuantity,
        CancellationToken cancellationToken)
    {
        string url = $"{_erpBaseUrl}/api/erp/orders/demo?targetQuantity={targetQuantity}";
        if (!string.IsNullOrWhiteSpace(machineCode))
        {
            url += $"&machineCode={Uri.EscapeDataString(machineCode)}";
        }

        using var response = await _httpClient
            .PostAsync(url, content: null, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var created = await response.Content
            .ReadFromJsonAsync<ErpPendingOrderDto>(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return created ?? throw new InvalidOperationException("Risposta vuota da ErpApi.");
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}

