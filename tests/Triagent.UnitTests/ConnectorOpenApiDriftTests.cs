using System.Text.Json;
using Shouldly;
using Triagent.Application.Connectors;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ConnectorOpenApiDriftTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Connector_response_dtos_match_the_published_mock_systems_schemas_and_routes()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mock-systems.v1.json")));
        var root = document.RootElement;
        var schemas = root.GetProperty("components").GetProperty("schemas");

        AssertSchema<CustomerDto>(schemas, "Customer");
        AssertSchema<OrderDto>(schemas, "Order");
        AssertSchema<SubscriptionDto>(schemas, "Subscription");
        AssertSchema<TicketDto>(schemas, "Ticket");
        AssertSchema<BillingResultDto>(schemas, "BillingResult");
        AssertSchema<EmailMessageDto>(schemas, "EmailMessage");

        AssertResponse(root, "GET", "/api/{tenant}/crm/customers/by-email/{email}", "Customer");
        AssertResponse(root, "GET", "/api/{tenant}/billing/orders", "Order", isArray: true);
        AssertResponse(root, "GET", "/api/{tenant}/billing/subscriptions", "Subscription", isArray: true);
        AssertResponse(root, "POST", "/api/{tenant}/billing/orders/{id}/refunds", "BillingResult", statusCode: "201");
        AssertResponse(root, "POST", "/api/{tenant}/billing/customers/{id}/credits", "BillingResult", statusCode: "201");
        AssertResponse(root, "POST", "/api/{tenant}/billing/subscriptions/{id}/cancellations", "BillingResult", statusCode: "201");
        AssertResponse(root, "GET", "/api/{tenant}/helpdesk/tickets/{id}", "Ticket");
        AssertResponse(root, "PUT", "/api/{tenant}/helpdesk/tickets/{id}", "Ticket");
        AssertResponse(root, "POST", "/api/{tenant}/helpdesk/tickets/{id}/notes", "Ticket");
        AssertResponse(root, "POST", "/api/{tenant}/helpdesk/tickets/{id}/replies", "Ticket");
        AssertResponse(root, "POST", "/api/{tenant}/email/send", "EmailMessage", statusCode: "202");

        AssertRequest(root, "PUT", "/api/{tenant}/helpdesk/tickets/{id}", "UpdateTicketRequest", "status", "priority", "addTags");
        AssertRequest(root, "POST", "/api/{tenant}/helpdesk/tickets/{id}/notes", "MessageRequest", "body");
        AssertRequest(root, "POST", "/api/{tenant}/helpdesk/tickets/{id}/replies", "MessageRequest", "body");
        AssertRequest(root, "POST", "/api/{tenant}/billing/orders/{id}/refunds", "RefundRequest", "amount", "currency", "reasonCode");
        AssertRequest(root, "POST", "/api/{tenant}/billing/customers/{id}/credits", "CreditRequest", "amount", "currency", "reasonCode");
        AssertRequest(root, "POST", "/api/{tenant}/billing/subscriptions/{id}/cancellations", "CancellationRequest", "effective", "reasonCode");
        AssertRequest(root, "POST", "/api/{tenant}/email/send", "EmailRequest", "to", "subject", "body");
    }

    private static void AssertSchema<TDto>(JsonElement schemas, string schemaName)
    {
        var properties = schemas.GetProperty(schemaName).GetProperty("properties").EnumerateObject()
            .Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        var dtoProperties = typeof(TDto).GetProperties().Select(property => JsonOptions.PropertyNamingPolicy!.ConvertName(property.Name))
            .ToHashSet(StringComparer.Ordinal);
        properties.ShouldBe(dtoProperties, $"MockSystems OpenAPI schema '{schemaName}' no longer matches connector DTO {typeof(TDto).Name}.");
    }

    private static void AssertResponse(JsonElement root, string method, string route, string schemaName,
        string statusCode = "200", bool isArray = false)
    {
        var operation = root.GetProperty("paths").GetProperty(route).GetProperty(method.ToLowerInvariant());
        var responseSchema = operation.GetProperty("responses").GetProperty(statusCode).GetProperty("content")
            .GetProperty("application/json").GetProperty("schema");
        if (isArray)
        {
            responseSchema.GetProperty("type").GetString().ShouldBe("array");
            responseSchema = responseSchema.GetProperty("items");
        }
        responseSchema.GetProperty("$ref").GetString().ShouldBe($"#/components/schemas/{schemaName}");
    }

    private static void AssertRequest(JsonElement root, string method, string route, string schemaName, params string[] expectedProperties)
    {
        var requestSchema = root.GetProperty("paths").GetProperty(route).GetProperty(method.ToLowerInvariant())
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        requestSchema.GetProperty("$ref").GetString().ShouldBe($"#/components/schemas/{schemaName}");
        var actualProperties = root.GetProperty("components").GetProperty("schemas").GetProperty(schemaName)
            .GetProperty("properties").EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        actualProperties.ShouldBe(expectedProperties.ToHashSet(StringComparer.Ordinal), $"MockSystems request schema '{schemaName}' changed; update connector payload mapping with its contract.");
    }
}
