using System.Collections.Concurrent;

namespace Triagent.MockSystems;

public sealed record Customer(string Id, string Email, string Plan, string Status, decimal CreditBalance = 0);
public sealed record Product(string Id, string Name, decimal Price);
public sealed record Order(string Id, string CustomerId, string ProductId, string Status, DateOnly DeliveryDate, decimal Total, decimal Refunded = 0);
public sealed record Subscription(string Id, string CustomerId, string Status, decimal MonthlyAmount, DateOnly RenewalDate, string? CancellationEffective = null, string? CancellationReasonCode = null);
public sealed record Ticket(string Id, string ExternalId, string CustomerEmail, string Subject, string Status, string Priority, string[] Tags, string[] Notes, string[] Replies);
public sealed record EmailMessage(string Id, string Tenant, string To, string Subject, string Body, DateTimeOffset SentAt);
public sealed record FaultSettings(int LatencyMs = 0, double ErrorRate = 0, bool Outage = false);
public sealed record BillingResult(string Operation, string ResourceId, decimal Amount, string Status, string? ReasonCode, string? Effective);

public sealed class MockSystemsState
{
    private readonly object _sync = new();
    private readonly Dictionary<string, TenantData> _tenants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BillingResult> _idempotency = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StoredWrite> _writeIdempotency = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<EmailMessage> _emails = new();
    private long _duplicateSuppressed;
    private FaultSettings _faults = new();
    private static readonly string[] FirstNames = ["ana", "ben", "cara", "dev", "eli", "faye", "gus", "hana", "ivan", "joy"];
    private static readonly string[] LastNames = ["silva", "patel", "chen", "morgan", "khan"];
    private static readonly string[] ProductNames = ["Everyday Mug", "Desk Lamp", "Travel Bottle", "Canvas Tote", "Wireless Mouse", "Notebook Set", "Coffee Press", "Phone Stand", "Reading Light", "Cable Kit", "Lunch Box", "Water Glass", "Desk Mat", "Pen Bundle", "Storage Box", "Wall Clock", "Key Ring", "Plant Pot", "Book Light", "Gift Card"];
    private static readonly string[] OrderStatuses = ["Processing", "Shipped", "Delivered", "Cancelled"];
    private static readonly DateOnly SeedDate = new(2026, 12, 9);

    public MockSystemsState() => Reset();

    public FaultSettings Faults { get { lock (_sync) return _faults; } }
    public long DuplicateSuppressed => Interlocked.Read(ref _duplicateSuppressed);
    public IReadOnlyCollection<EmailMessage> Emails => _emails.ToArray();
    public IReadOnlyList<string> TenantNames { get { lock (_sync) return _tenants.Keys.Order().ToArray(); } }

    public void Reset()
    {
        lock (_sync)
        {
            _tenants.Clear();
            foreach (var tenant in new[] { "acme-retail", "globex" }) _tenants.Add(tenant, SeedTenant(tenant));
            _idempotency.Clear();
            _writeIdempotency.Clear();
            while (_emails.TryDequeue(out _)) { }
            _faults = new FaultSettings();
            Interlocked.Exchange(ref _duplicateSuppressed, 0);
        }
    }

    public void SetFaults(FaultSettings faults) { lock (_sync) _faults = faults; }
    public object Snapshot()
    {
        lock (_sync) return new { tenants = _tenants.ToDictionary(pair => pair.Key, pair => new { customers = pair.Value.Customers.Count, products = pair.Value.Products.Count, orders = pair.Value.Orders.Count, subscriptions = pair.Value.Subscriptions.Count, tickets = pair.Value.Tickets.Count }), faults = _faults, emailCount = _emails.Count, duplicateSuppressed = DuplicateSuppressed };
    }

    public IReadOnlyList<Customer> Customers(string tenant) { lock (_sync) return Get(tenant)?.Customers.ToArray() ?? []; }
    public Customer? FindCustomer(string tenant, string email) { lock (_sync) return Get(tenant)?.Customers.FirstOrDefault(x => string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase)); }
    public IReadOnlyList<Product> Products(string tenant) { lock (_sync) return Get(tenant)?.Products.ToArray() ?? []; }
    public IReadOnlyList<Order> Orders(string tenant, string? customerId = null, int? limit = null) { lock (_sync) return Get(tenant)?.Orders.Where(x => customerId is null || x.CustomerId == customerId).Take(limit ?? int.MaxValue).ToArray() ?? []; }
    public IReadOnlyList<Subscription> Subscriptions(string tenant, string? customerId = null) { lock (_sync) return Get(tenant)?.Subscriptions.Where(x => customerId is null || x.CustomerId == customerId).ToArray() ?? []; }
    public IReadOnlyList<Ticket> Tickets(string tenant) { lock (_sync) return Get(tenant)?.Tickets.ToArray() ?? []; }

    public Ticket? ImportTicket(string tenant, string externalId, string customerEmail, string subject)
    {
        lock (_sync)
        {
            var data = Get(tenant); if (data is null) return null;
            var existing = data.Tickets.FindIndex(x => x.ExternalId == externalId);
            var ticket = existing >= 0
                ? data.Tickets[existing] with { CustomerEmail = customerEmail, Subject = subject }
                : new Ticket($"{tenant}-tic-{externalId}", externalId, customerEmail, subject, "open", "normal", [], [], []);
            if (existing >= 0) data.Tickets[existing] = ticket; else data.Tickets.Add(ticket);
            return ticket;
        }
    }

    public Ticket? UpdateTicket(string tenant, string id, string? status, string? priority, string[]? addTags, string? idempotencyKey = null) =>
        ExecuteWrite(tenant, idempotencyKey, "update_ticket", id, data =>
        {
            var index = data.Tickets.FindIndex(x => x.Id == id); if (index < 0) return null;
            var old = data.Tickets[index]; var updated = old with { Status = status ?? old.Status, Priority = priority ?? old.Priority, Tags = old.Tags.Concat(addTags ?? []).Distinct(StringComparer.Ordinal).ToArray() };
            data.Tickets[index] = updated; return updated;
        });

    public Ticket? AddNote(string tenant, string id, string note, string? idempotencyKey = null) =>
        ExecuteWrite(tenant, idempotencyKey, "add_note", id, data => ChangeTicket(data, id, t => t with { Notes = [.. t.Notes, note] }));

    public Ticket? AddReply(string tenant, string id, string reply, string? idempotencyKey = null) =>
        ExecuteWrite(tenant, idempotencyKey, "add_reply", id, data => ChangeTicket(data, id, t => t with { Replies = [.. t.Replies, reply] }));

    public EmailMessage SendEmail(string tenant, string to, string subject, string body, string? idempotencyKey = null) =>
        ExecuteWrite(tenant, idempotencyKey, "send_email", to, _ =>
        {
            var message = new EmailMessage(Guid.NewGuid().ToString("N"), tenant, to, subject, body, DateTimeOffset.UtcNow);
            _emails.Enqueue(message);
            return message;
        })!;

    public (BillingResult Result, bool Duplicate) ApplyBilling(string tenant, string key, string operation, string resourceId, decimal amount, string? reasonCode = null, string? effective = null)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 200) throw new ArgumentException("A valid Idempotency-Key header is required.", nameof(key));
        lock (_sync)
        {
            var scopedKey = $"{tenant}|{key}";
            if (_idempotency.TryGetValue(scopedKey, out var existing)) { Interlocked.Increment(ref _duplicateSuppressed); return (existing, true); }
            var data = Get(tenant) ?? throw new InvalidOperationException("Tenant does not exist.");
            if (operation == "refund")
            {
                var order = data.Orders.FirstOrDefault(x => x.Id == resourceId);
                if (order is null || amount <= 0 || amount > order.Total - order.Refunded) throw new InvalidOperationException("Refund amount must be positive and cannot exceed the order's remaining total.");
                var index = data.Orders.FindIndex(x => x.Id == resourceId); data.Orders[index] = data.Orders[index] with { Refunded = data.Orders[index].Refunded + amount };
            }
            else if (operation == "cancel_subscription")
            {
                var index = data.Subscriptions.FindIndex(x => x.Id == resourceId);
                if (index < 0 || data.Subscriptions[index].Status != "active" || (effective is not "now" and not "period_end")) throw new InvalidOperationException("Only an active subscription in this tenant can be cancelled with effective now or period_end.");
                data.Subscriptions[index] = effective == "now"
                    ? data.Subscriptions[index] with { Status = "cancelled", CancellationEffective = effective, CancellationReasonCode = reasonCode }
                    : data.Subscriptions[index] with { CancellationEffective = effective, CancellationReasonCode = reasonCode };
            }
            else if (operation == "credit")
            {
                var index = data.Customers.FindIndex(x => x.Id == resourceId);
                if (index < 0 || amount <= 0) throw new InvalidOperationException("A positive credit amount and customer in this tenant are required.");
                data.Customers[index] = data.Customers[index] with { CreditBalance = data.Customers[index].CreditBalance + amount };
            }
            else
            {
                throw new InvalidOperationException("Unsupported billing operation.");
            }
            var result = new BillingResult(operation, resourceId, amount, "accepted", reasonCode, effective); _idempotency.Add(scopedKey, result); return (result, false);
        }
    }

    private T? ExecuteWrite<T>(string tenant, string? idempotencyKey, string operation, string resourceId,
        Func<TenantData, T?> apply) where T : class
    {
        if (idempotencyKey is not null && (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200))
            throw new ArgumentException("Idempotency-Key must be 1-200 characters when supplied.", nameof(idempotencyKey));
        lock (_sync)
        {
            var scopedKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : $"{tenant}|write|{idempotencyKey}";
            if (scopedKey is not null && _writeIdempotency.TryGetValue(scopedKey, out var existing))
            {
                if (!string.Equals(existing.Operation, operation, StringComparison.Ordinal) ||
                    !string.Equals(existing.ResourceId, resourceId, StringComparison.Ordinal))
                    throw new InvalidOperationException("The Idempotency-Key was already used for a different write.");
                Interlocked.Increment(ref _duplicateSuppressed);
                return (T?)existing.Response;
            }
            var data = Get(tenant); if (data is null) return null;
            var result = apply(data);
            if (result is not null && scopedKey is not null)
                _writeIdempotency.Add(scopedKey, new StoredWrite(operation, resourceId, result));
            return result;
        }
    }

    private static Ticket? ChangeTicket(TenantData data, string id, Func<Ticket, Ticket> update)
    {
        var index = data.Tickets.FindIndex(x => x.Id == id); if (index < 0) return null;
        return data.Tickets[index] = update(data.Tickets[index]);
    }
    private TenantData? Get(string tenant) => _tenants.GetValueOrDefault(tenant);
    private sealed record StoredWrite(string Operation, string ResourceId, object Response);

    private static TenantData SeedTenant(string tenant)
    {
        var customers = Enumerable.Range(0, 50).Select(i => new Customer($"{tenant}-cus-{i + 1:000}", $"{FirstNames[i % FirstNames.Length]}.{LastNames[(i / FirstNames.Length) % LastNames.Length]}{i / 50}@example.test", i % 3 == 0 ? "plus" : "standard", i % 17 == 0 ? "suspended" : "active")).ToList();
        var products = ProductNames.Select((name, i) => new Product($"{tenant}-prd-{i + 1:000}", name, 9m + (i * 23m % 472m))).ToList();
        var orders = Enumerable.Range(0, 150).Select(i => new Order($"{tenant}-ord-{i + 1:000}", customers[i % 50].Id, products[i % 20].Id, OrderStatuses[i % 4], SeedDate.AddDays(-(i % 91)), 9m + (i * 31m % 472m))).ToList();
        var subscriptions = Enumerable.Range(0, 40).Select(i => new Subscription($"{tenant}-sub-{i + 1:000}", customers[i % 50].Id, i % 10 == 0 ? "paused" : i % 13 == 0 ? "cancelled" : "active", 5m + i % 96, SeedDate.AddDays(1 + i % 30))).ToList();
        return new TenantData(customers, products, orders, subscriptions, []);
    }
    private sealed record TenantData(List<Customer> Customers, List<Product> Products, List<Order> Orders, List<Subscription> Subscriptions, List<Ticket> Tickets);
}
