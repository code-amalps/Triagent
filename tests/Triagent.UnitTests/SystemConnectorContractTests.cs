using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Shouldly;
using Triagent.Application.Connectors;
using Triagent.Infrastructure.Connectors;
using Triagent.MockSystems;
using Xunit;

namespace Triagent.UnitTests;

public sealed class SystemConnectorContractTests
{
    [Fact]
    public async Task Four_typed_connectors_map_mock_systems_requests_and_responses()
    {
        await using var app = MockSystemsApi.Configure([], builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        using var http = app.GetTestClient();
        var guard = new ConnectorAddressGuard(new StaticResolver(System.Net.IPAddress.Parse("8.8.8.8")));
        var crm = new CrmConnector(CreateTransport("crm", http, guard), "acme-retail");
        var billing = new BillingConnector(CreateTransport("billing", http, guard), "acme-retail");
        var helpdesk = new HelpdeskConnector(CreateTransport("helpdesk", http, guard), "acme-retail");
        var email = new EmailConnector(CreateTransport("email", http, guard), "acme-retail");

        var customer = await crm.FindCustomerAsync("ben.silva0@example.test");
        customer.ShouldNotBeNull();
        customer.Email.ShouldBe("ben.silva0@example.test");
        var orders = await billing.GetOrdersAsync(customer.Id, limit: 2);
        orders.Count.ShouldBe(2);
        orders.All(x => x.CustomerId == customer.Id).ShouldBeTrue();
        var subscription = await billing.GetSubscriptionAsync(customer.Id);
        subscription.ShouldNotBeNull();

        var imported = await http.PostAsJsonAsync("/api/acme-retail/helpdesk/tickets", new { externalId = "ACME-1001", customerEmail = customer.Email, subject = "Synthetic order question" });
        imported.StatusCode.ShouldBe(HttpStatusCode.OK);
        var ticket = await imported.Content.ReadFromJsonAsync<TicketDto>();
        ticket.ShouldNotBeNull();
        (await helpdesk.AddInternalNoteAsync(ticket.Id, "Checking order status.")).ShouldNotBeNull();
        (await helpdesk.UpdateTicketAsync(ticket.Id, "pending", "high", ["needs-human"]))!.Tags.ShouldContain("needs-human");
        (await helpdesk.AddReplyAsync(ticket.Id, "We are checking this for you.")).ShouldNotBeNull();

        var refund = await billing.IssueRefundAsync("acme-retail-ord-003", 10m, "USD", "damaged", "contract-refund-01");
        refund.Operation.ShouldBe("refund");
        var repeatedRefund = await billing.IssueRefundAsync("acme-retail-ord-003", 10m, "USD", "damaged", "contract-refund-01");
        repeatedRefund.ShouldBe(refund);
        var credit = await billing.ApplyCreditAsync(customer.Id, 12m, "USD", "service_recovery", "contract-credit-01");
        credit.Operation.ShouldBe("credit");
        (await crm.FindCustomerAsync(customer.Email))!.CreditBalance.ShouldBe(12m);
        var cancellation = await billing.CancelSubscriptionAsync(subscription.Id, "period_end", "customer_request", "contract-cancel-01");
        cancellation.Effective.ShouldBe("period_end");
        var sent = await email.SendAsync(customer.Email, "Order update", "Your request is being reviewed.");
        sent.Tenant.ShouldBe("acme-retail");
        (await http.GetFromJsonAsync<System.Text.Json.JsonElement>("/admin/emails")).GetArrayLength().ShouldBe(1);
    }

    private static IConnector CreateTransport(string name, HttpClient http, ConnectorAddressGuard guard) =>
        new ConnectorHttpClient(new ConnectorOptions(name, new Uri("http://mock.example.test/"), TimeSpan.FromSeconds(2), AllowPrivateNetworks: true), http, guard);

    private sealed class StaticResolver(System.Net.IPAddress address) : IConnectorDnsResolver
    {
        public Task<System.Net.IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => Task.FromResult(new[] { address });
    }
}
