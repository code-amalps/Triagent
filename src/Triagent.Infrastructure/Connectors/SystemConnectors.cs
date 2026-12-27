using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Triagent.Application.Connectors;

namespace Triagent.Infrastructure.Connectors;

public sealed class HelpdeskConnector(IConnector connector, string tenantNamespace) : IHelpdeskConnector
{
    public Task<TicketDto?> GetTicketAsync(string ticketId, CancellationToken cancellationToken = default) =>
        ConnectorJson.GetOptionalAsync<TicketDto>(connector, $"api/{Escape(tenantNamespace)}/helpdesk/tickets/{Escape(ticketId)}", cancellationToken);

    public Task<TicketDto?> UpdateTicketAsync(string ticketId, string? status, string? priority, IReadOnlyCollection<string>? addTags, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        ConnectorJson.SendOptionalAsync<TicketDto>(connector, HttpMethod.Put, $"api/{Escape(tenantNamespace)}/helpdesk/tickets/{Escape(ticketId)}", new { status, priority, addTags = addTags?.ToArray() }, idempotencyKey, cancellationToken);

    public Task<TicketDto?> AddInternalNoteAsync(string ticketId, string note, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        ConnectorJson.SendOptionalAsync<TicketDto>(connector, HttpMethod.Post, $"api/{Escape(tenantNamespace)}/helpdesk/tickets/{Escape(ticketId)}/notes", new { body = note }, idempotencyKey, cancellationToken);

    public Task<TicketDto?> AddReplyAsync(string ticketId, string body, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        ConnectorJson.SendOptionalAsync<TicketDto>(connector, HttpMethod.Post, $"api/{Escape(tenantNamespace)}/helpdesk/tickets/{Escape(ticketId)}/replies", new { body }, idempotencyKey, cancellationToken);

    private static string Escape(string value) => Uri.EscapeDataString(value);
}

public sealed class CrmConnector(IConnector connector, string tenantNamespace) : ICrmConnector
{
    public Task<CustomerDto?> FindCustomerAsync(string email, CancellationToken cancellationToken = default) =>
        ConnectorJson.GetOptionalAsync<CustomerDto>(connector, $"api/{Uri.EscapeDataString(tenantNamespace)}/crm/customers/by-email/{Uri.EscapeDataString(email)}", cancellationToken);
}

public sealed class BillingConnector(IConnector connector, string tenantNamespace) : IBillingConnector
{
    public async Task<IReadOnlyList<OrderDto>> GetOrdersAsync(string customerId, int limit = 10, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(limit), "Order lookup limit must be between 1 and 10.");
        var path = $"api/{Uri.EscapeDataString(tenantNamespace)}/billing/orders?customerId={Uri.EscapeDataString(customerId)}&limit={limit}";
        return await ConnectorJson.GetRequiredAsync<List<OrderDto>>(connector, path, cancellationToken);
    }

    public async Task<SubscriptionDto?> GetSubscriptionAsync(string customerId, CancellationToken cancellationToken = default)
    {
        var subscriptions = await ConnectorJson.GetRequiredAsync<List<SubscriptionDto>>(connector, $"api/{Uri.EscapeDataString(tenantNamespace)}/billing/subscriptions?customerId={Uri.EscapeDataString(customerId)}", cancellationToken);
        return subscriptions.FirstOrDefault(x => x.Status == "active");
    }

    public Task<BillingResultDto> IssueRefundAsync(string orderId, decimal amount, string currency, string reasonCode, string idempotencyKey, CancellationToken cancellationToken = default) =>
        ConnectorJson.SendRequiredAsync<BillingResultDto>(connector, HttpMethod.Post, $"api/{Uri.EscapeDataString(tenantNamespace)}/billing/orders/{Uri.EscapeDataString(orderId)}/refunds", new { amount, currency, reasonCode }, idempotencyKey, cancellationToken);

    public Task<BillingResultDto> ApplyCreditAsync(string customerId, decimal amount, string currency, string reasonCode, string idempotencyKey, CancellationToken cancellationToken = default) =>
        ConnectorJson.SendRequiredAsync<BillingResultDto>(connector, HttpMethod.Post, $"api/{Uri.EscapeDataString(tenantNamespace)}/billing/customers/{Uri.EscapeDataString(customerId)}/credits", new { amount, currency, reasonCode }, idempotencyKey, cancellationToken);

    public Task<BillingResultDto> CancelSubscriptionAsync(string subscriptionId, string effective, string reasonCode, string idempotencyKey, CancellationToken cancellationToken = default) =>
        ConnectorJson.SendRequiredAsync<BillingResultDto>(connector, HttpMethod.Post, $"api/{Uri.EscapeDataString(tenantNamespace)}/billing/subscriptions/{Uri.EscapeDataString(subscriptionId)}/cancellations", new { effective, reasonCode }, idempotencyKey, cancellationToken);
}

public sealed class EmailConnector(IConnector connector, string tenantNamespace) : IEmailConnector
{
    public Task<EmailMessageDto> SendAsync(string to, string subject, string body, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        ConnectorJson.SendRequiredAsync<EmailMessageDto>(connector, HttpMethod.Post, $"api/{Uri.EscapeDataString(tenantNamespace)}/email/send", new { to, subject, body }, idempotencyKey, cancellationToken);
}

internal static class ConnectorJson
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<T?> GetOptionalAsync<T>(IConnector connector, string path, CancellationToken cancellationToken)
    {
        using var response = await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, path), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return default;
        EnsureSuccess(connector, response);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
    }

    public static async Task<T> GetRequiredAsync<T>(IConnector connector, string path, CancellationToken cancellationToken)
    {
        using var response = await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, path), cancellationToken);
        EnsureSuccess(connector, response);
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)) ?? throw new JsonException("Connector returned an empty response body.");
    }

    public static async Task<T?> SendOptionalAsync<T>(IConnector connector, HttpMethod method, string path, object body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(connector, method, path, body, idempotencyKey, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return default;
        EnsureSuccess(connector, response);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
    }

    public static async Task<T> SendRequiredAsync<T>(IConnector connector, HttpMethod method, string path, object body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(connector, method, path, body, idempotencyKey, cancellationToken);
        EnsureSuccess(connector, response);
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)) ?? throw new JsonException("Connector returned an empty response body.");
    }

    private static Task<HttpResponseMessage> SendAsync(IConnector connector, HttpMethod method, string path, object body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var headers = idempotencyKey is null ? null : new Dictionary<string, string> { ["Idempotency-Key"] = idempotencyKey };
        var json = JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions);
        return connector.SendAsync(new ConnectorRequest(method, path, json, "application/json", headers), cancellationToken);
    }

    private static void EnsureSuccess(IConnector connector, HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) throw new ConnectorResponseException(response.StatusCode, connector.Name);
    }
}
