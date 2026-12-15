using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniSmartFactory.Contracts.Erp;
using MiniSmartFactory.MesWorker.Options;

namespace MiniSmartFactory.MesWorker.Services;

/// <summary>
/// Client HTTP tipizzato per integrare il mock ERP con timeout esplicito e retry controllati.
/// Usa un singolo HttpClient longevo con SocketsHttpHandler (best practice .NET anti socket exhaustion).
/// </summary>
public sealed class ErpApiClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly MesWorkerOptions _options;
    private readonly ILogger<ErpApiClient> _logger;

    public ErpApiClient(IOptions<MesWorkerOptions> options, ILogger<ErpApiClient> logger)
    {
        _options = options.Value;
        _logger = logger;

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        _httpClient = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri(_options.ErpBaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(Math.Max(1, _options.ErpTimeoutSeconds))
        };
    }

    public Task<IReadOnlyList<ErpPendingOrderDto>> GetPendingOrdersAsync(CancellationToken cancellationToken)
    {
        return ExecuteWithRetryAsync(
            operationName: "GET /api/erp/orders/pending",
            action: async ct =>
            {
                using HttpResponseMessage response = await _httpClient.GetAsync("api/erp/orders/pending", ct);
                response.EnsureSuccessStatusCode();

                var orders = await response.Content.ReadFromJsonAsync<List<ErpPendingOrderDto>>(cancellationToken: ct);
                return (IReadOnlyList<ErpPendingOrderDto>)(orders ?? []);
            },
            cancellationToken: cancellationToken);
    }

    public Task<ErpOrderCompletionResponse> CompleteOrderAsync(
        ErpOrderCompletionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string encodedOrderCode = Uri.EscapeDataString(request.OrderCode);

        return ExecuteWithRetryAsync(
            operationName: $"POST /api/erp/orders/{request.OrderCode}/complete",
            action: async ct =>
            {
                using HttpResponseMessage response = await _httpClient.PostAsJsonAsync(
                    $"api/erp/orders/{encodedOrderCode}/complete",
                    request,
                    ct);

                // Un errore 4xx (es. 400 Bad Request) è un errore di validazione: inutile ritentare.
                if ((int)response.StatusCode >= 400 && (int)response.StatusCode < 500 &&
                    response.StatusCode != HttpStatusCode.RequestTimeout)
                {
                    string body = await response.Content.ReadAsStringAsync(ct);
                    throw new InvalidOperationException(
                        $"ERP ha rifiutato il consuntivo per {request.OrderCode} con HTTP {(int)response.StatusCode}: {body}");
                }

                response.EnsureSuccessStatusCode();

                var result = await response.Content.ReadFromJsonAsync<ErpOrderCompletionResponse>(cancellationToken: ct)
                    ?? throw new InvalidOperationException("Risposta JSON vuota ricevuta dal mock ERP.");

                return result;
            },
            cancellationToken: cancellationToken);
    }

    private async Task<T> ExecuteWithRetryAsync<T>(
        string operationName,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        int maxAttempts = Math.Max(1, _options.ErpMaxRetries);
        Exception? lastError = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                return await action(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidOperationException)
            {
                // Errore non transitorio (es. 400 Bad Request): rilancia subito senza retry.
                throw;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                lastError = ex;
                int delaySeconds = attempt; // Backoff breve controllato: 1s, 2s...
                _logger.LogWarning(
                    "[ERP] Tentativo {Attempt}/{Max} fallito per {Operation}: {Error}. Nuovo tentativo tra {Delay}s.",
                    attempt,
                    maxAttempts,
                    operationName,
                    ex.Message,
                    delaySeconds);

                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw new HttpRequestException(
            $"Operazione ERP '{operationName}' fallita dopo {maxAttempts} tentativi: {lastError?.Message}",
            lastError);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}

