using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TokenGate.Core.Models;

namespace TokenGate.Core.Budgets;

/// <summary>Writes fired alerts to the structured log.</summary>
public sealed class ConsoleAlertSink : IAlertSink
{
    private readonly ILogger<ConsoleAlertSink> _logger;

    public ConsoleAlertSink(ILogger<ConsoleAlertSink> logger) => _logger = logger;

    public string Name => "console";

    public Task SendAsync(AlertRecord alert, CancellationToken cancellationToken)
    {
        _logger.LogWarning(
            "ALERT {AlertType} tenant={TenantId} budget={BudgetId} threshold={Threshold} period={Period}: {Message}",
            alert.Type,
            alert.TenantId,
            alert.BudgetId,
            alert.ThresholdPercent,
            alert.Period,
            alert.Message);
        return Task.CompletedTask;
    }
}

/// <summary>Posts fired alerts as JSON to the configured webhook.</summary>
public sealed class WebhookAlertSink : IAlertSink
{
    private readonly HttpClient _client;
    private readonly IOptionsMonitor<BudgetOptions> _options;
    private readonly ILogger<WebhookAlertSink> _logger;

    public WebhookAlertSink(
        HttpClient client,
        IOptionsMonitor<BudgetOptions> options,
        ILogger<WebhookAlertSink> logger)
    {
        _client = client;
        _options = options;
        _logger = logger;
    }

    public string Name => "webhook";

    public async Task SendAsync(AlertRecord alert, CancellationToken cancellationToken)
    {
        var url = _options.CurrentValue.WebhookUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            id = alert.Id,
            type = alert.Type,
            tenantId = alert.TenantId,
            budgetId = alert.BudgetId,
            thresholdPercent = alert.ThresholdPercent,
            period = alert.Period,
            message = alert.Message,
            createdAt = alert.CreatedAt
        }, JsonDefaults.Api);

        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(100, _options.CurrentValue.WebhookTimeoutMs)));

        using var response = await _client.PostAsync(url, content, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "Alert webhook returned {StatusCode} for alert {AlertId}.",
                (int)response.StatusCode,
                alert.Id);
            throw new InvalidOperationException($"Webhook returned {(int)response.StatusCode}.");
        }
    }
}

/// <summary>Sends an alert to every registered sink, isolating sink failures.</summary>
public sealed class AlertDispatcher : IAlertDispatcher
{
    private readonly IEnumerable<IAlertSink> _sinks;
    private readonly ILogger<AlertDispatcher> _logger;

    public AlertDispatcher(IEnumerable<IAlertSink> sinks, ILogger<AlertDispatcher> logger)
    {
        _sinks = sinks;
        _logger = logger;
    }

    public async Task<string?> DispatchAsync(AlertRecord alert, CancellationToken cancellationToken)
    {
        var errors = new List<string>();

        foreach (var sink in _sinks)
        {
            try
            {
                await sink.SendAsync(alert, cancellationToken);
            }
            catch (Exception ex)
            {
                errors.Add($"{sink.Name}: {ex.Message}");
                _logger.LogWarning(ex, "Alert sink {Sink} failed for alert {AlertId}.", sink.Name, alert.Id);
            }
        }

        return errors.Count == 0 ? null : string.Join("; ", errors);
    }
}
