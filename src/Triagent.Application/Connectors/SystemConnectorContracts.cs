using System.Net;

namespace Triagent.Application.Connectors;

public sealed record CustomerDto(string Id, string Email, string Plan, string Status, decimal CreditBalance = 0);
public sealed record OrderDto(string Id, string CustomerId, string ProductId, string Status, DateOnly DeliveryDate, decimal Total, decimal Refunded);
public sealed record SubscriptionDto(string Id, string CustomerId, string Status, decimal MonthlyAmount, DateOnly RenewalDate, string? CancellationEffective = null, string? CancellationReasonCode = null);
public sealed record TicketDto(string Id, string ExternalId, string CustomerEmail, string Subject, string Status, string Priority, string[] Tags, string[] Notes, string[] Replies);
public sealed record BillingResultDto(string Operation, string ResourceId, decimal Amount, string Status, string? ReasonCode = null, string? Effective = null);
public sealed record EmailMessageDto(string Id, string Tenant, string To, string Subject, string Body, DateTimeOffset SentAt);

public interface IHelpdeskConnector
{
    Task<TicketDto?> GetTicketAsync(string ticketId, CancellationToken cancellationToken = default);
    Task<TicketDto?> UpdateTicketAsync(string ticketId, string? status, string? priority, IReadOnlyCollection<string>? addTags, string? idempotencyKey = null, CancellationToken cancellationToken = default);
    Task<TicketDto?> AddInternalNoteAsync(string ticketId, string note, string? idempotencyKey = null, CancellationToken cancellationToken = default);
    Task<TicketDto?> AddReplyAsync(string ticketId, string body, string? idempotencyKey = null, CancellationToken cancellationToken = default);
}

public interface ICrmConnector
{
    Task<CustomerDto?> FindCustomerAsync(string email, CancellationToken cancellationToken = default);
}

public interface IBillingConnector
{
    Task<IReadOnlyList<OrderDto>> GetOrdersAsync(string customerId, int limit = 10, CancellationToken cancellationToken = default);
    Task<SubscriptionDto?> GetSubscriptionAsync(string customerId, CancellationToken cancellationToken = default);
    Task<BillingResultDto> IssueRefundAsync(string orderId, decimal amount, string currency, string reasonCode, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<BillingResultDto> ApplyCreditAsync(string customerId, decimal amount, string currency, string reasonCode, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<BillingResultDto> CancelSubscriptionAsync(string subscriptionId, string effective, string reasonCode, string idempotencyKey, CancellationToken cancellationToken = default);
}

public interface IEmailConnector
{
    Task<EmailMessageDto> SendAsync(string to, string subject, string body, string? idempotencyKey = null, CancellationToken cancellationToken = default);
}

public interface IConnectorCredentialProtector
{
    byte[] Protect(string plaintext, string context);
    string Unprotect(ReadOnlySpan<byte> ciphertext, string context);
}

public sealed class ConnectorResponseException(HttpStatusCode statusCode, string connectorName)
    : Exception($"Connector '{connectorName}' returned HTTP {(int)statusCode} ({statusCode}).")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}
