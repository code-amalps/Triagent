using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Shouldly;
using Triagent.Application.Connectors;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Resilience;
using Triagent.Worker;
using Xunit;

namespace Triagent.UnitTests;

/// <summary>
/// M5-S03 resilience policy unit tests: dependency-free retry/backoff with jitter and circuit breakers for
/// connectors and LLM providers, optional fallback provider behavior, and provider_unavailable escalation
/// through the orchestrator using a fake LLM HTTP handler.
/// </summary>
public sealed class ResilienceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Circuit_breaker_opens_after_threshold_and_half_opens_after_cooldown()
    {
        var time = new RecordingResilienceTimeProvider(Start);
        var logger = new CapturingLogger<object>();
        var breaker = new CircuitBreaker("llm:test", new CircuitBreakerOptions(2, TimeSpan.FromSeconds(30)), time, logger);

        breaker.State.ShouldBe(CircuitState.Closed);
        breaker.TryEnter(out _).ShouldBeTrue();
        breaker.RecordFailure();
        breaker.State.ShouldBe(CircuitState.Closed);

        breaker.TryEnter(out _).ShouldBeTrue();
        breaker.RecordFailure();
        breaker.State.ShouldBe(CircuitState.Open);
        breaker.TryEnter(out var retryAfter).ShouldBeFalse();
        retryAfter.ShouldBe(TimeSpan.FromSeconds(30));
        logger.Entries.ShouldContain(entry => entry.Message.Contains("opened after 2 consecutive transient failures"));

        time.Advance(TimeSpan.FromSeconds(30));
        breaker.State.ShouldBe(CircuitState.HalfOpen);
        breaker.TryEnter(out _).ShouldBeTrue();
        breaker.TryEnter(out _).ShouldBeFalse("only one half-open trial call is admitted at a time");
        breaker.RecordSuccess();
        breaker.State.ShouldBe(CircuitState.Closed);
        breaker.TryEnter(out _).ShouldBeTrue();
        logger.Entries.ShouldContain(entry => entry.Message.Contains("closed after a successful call"));
    }

    [Fact]
    public void Circuit_breaker_reopens_after_failed_trial_and_releases_abandoned_trial()
    {
        var time = new RecordingResilienceTimeProvider(Start);
        var breaker = new CircuitBreaker("connector:crm", new CircuitBreakerOptions(1, TimeSpan.FromSeconds(10)), time);

        breaker.TryEnter(out _).ShouldBeTrue();
        breaker.RecordFailure();
        breaker.State.ShouldBe(CircuitState.Open);
        time.Advance(TimeSpan.FromSeconds(10));
        breaker.TryEnter(out _).ShouldBeTrue();
        breaker.RecordFailure();
        breaker.State.ShouldBe(CircuitState.Open);
        breaker.TryEnter(out var retryAfter).ShouldBeFalse();
        retryAfter.ShouldBe(TimeSpan.FromSeconds(10));

        time.Advance(TimeSpan.FromSeconds(10));
        breaker.TryEnter(out _).ShouldBeTrue();
        breaker.Abandon();
        breaker.TryEnter(out _).ShouldBeTrue("an abandoned trial releases the half-open permit");
    }

    [Fact]
    public async Task Circuit_breaker_half_open_admits_exactly_one_concurrent_probe()
    {
        var time = new RecordingResilienceTimeProvider(Start);
        var breaker = new CircuitBreaker("llm:concurrent", new CircuitBreakerOptions(1, TimeSpan.FromSeconds(30)), time);
        breaker.TryEnter(out _).ShouldBeTrue();
        breaker.RecordFailure();
        breaker.State.ShouldBe(CircuitState.Open);

        time.Advance(TimeSpan.FromSeconds(30));
        const int callers = 16;
        using var barrier = new Barrier(callers);
        var tasks = Enumerable.Range(0, callers).Select(index => Task.Run(() =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return breaker.TryEnter(out _);
        })).ToArray();
        var admitted = await Task.WhenAll(tasks);
        admitted.Count(entered => entered).ShouldBe(1, "exactly one concurrent call may be admitted as the half-open probe");

        // The in-flight probe failed: the breaker reopens for a full cooldown and admits nothing.
        breaker.RecordFailure();
        breaker.State.ShouldBe(CircuitState.Open);
        breaker.TryEnter(out var retryAfter).ShouldBeFalse();
        retryAfter.ShouldBe(TimeSpan.FromSeconds(30));

        // After the next cooldown one probe is admitted again; success closes the circuit.
        time.Advance(TimeSpan.FromSeconds(30));
        breaker.TryEnter(out _).ShouldBeTrue();
        breaker.TryEnter(out _).ShouldBeFalse();
        breaker.RecordSuccess();
        breaker.State.ShouldBe(CircuitState.Closed);
    }

    [Fact]
    public void Retry_budgets_are_bounded_and_worker_heartbeat_renewal_is_validated()
    {
        var llmDefault = RetryBudget.WorstCaseLlmCall(OpenAiOptions(maxRetries: 2, baseDelayMs: 200, timeoutSeconds: 30));
        // 4 attempts (initial + 2 retries + schema fallback) * 30s timeout + max jittered backoff (250ms + 500ms).
        llmDefault.ShouldBe(TimeSpan.FromSeconds(120) + TimeSpan.FromMilliseconds(750));
        llmDefault.ShouldBeGreaterThan(WorkerLeasePolicy.Default.LeaseDuration,
            "the default worst-case LLM call exceeds one 2m lease, so the worker must renew the lease by heartbeat");
        WorkerLeasePolicy.Default.RenewsLeaseBeforeExpiry.ShouldBeTrue();
        WorkerLeasePolicy.Default.HeartbeatInterval.ShouldBeLessThan(WorkerLeasePolicy.Default.LeaseDuration);

        var connectorDefault = RetryBudget.WorstCaseConnectorCall(new ConnectorOptions(
            "crm", new Uri("https://connector.example.test/"), TimeSpan.FromSeconds(10), MaxRetries: 2, RetryBaseDelayMs: 100));
        // 3 attempts * 10s timeout + max jittered backoff (150ms + 300ms).
        connectorDefault.ShouldBe(TimeSpan.FromSeconds(30) + TimeSpan.FromMilliseconds(450));
        connectorDefault.ShouldBeLessThan(TimeSpan.FromHours(1));

        Should.Throw<InvalidOperationException>(() => WorkerLeasePolicy.Validate(
            new WorkerLeasePolicy(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1))))
            .Message.ShouldContain("shorter than the lease duration");
        Should.Throw<InvalidOperationException>(() => WorkerLeasePolicy.Validate(
            new WorkerLeasePolicy(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(1))))
            .Message.ShouldContain("shorter than the lease duration");
        WorkerLeasePolicy.Validate(new WorkerLeasePolicy(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1)))
            .RenewsLeaseBeforeExpiry.ShouldBeTrue();
        Should.Throw<InvalidOperationException>(() => WorkerLeasePolicy.Validate(
            new WorkerLeasePolicy(TimeSpan.FromHours(2), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1))))
            .Message.ShouldContain("no longer than one hour");
        Should.Throw<InvalidOperationException>(() => WorkerLeasePolicy.Validate(
            new WorkerLeasePolicy(TimeSpan.FromMinutes(2), TimeSpan.Zero, TimeSpan.FromSeconds(1))))
            .Message.ShouldContain("heartbeat interval must be positive");

        var configured = WorkerLeasePolicy.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Worker:LeaseSeconds"] = "90", ["Worker:HeartbeatSeconds"] = "20", ["Worker:PollSeconds"] = "2" }).Build());
        configured.LeaseDuration.ShouldBe(TimeSpan.FromSeconds(90));
        configured.HeartbeatInterval.ShouldBe(TimeSpan.FromSeconds(20));
        configured.PollInterval.ShouldBe(TimeSpan.FromSeconds(2));

        var invalidConfiguration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Worker:LeaseSeconds"] = "120", ["Worker:HeartbeatSeconds"] = "90" }).Build();
        Should.Throw<InvalidOperationException>(() => WorkerLeasePolicy.FromConfiguration(invalidConfiguration))
            .Message.ShouldContain("shorter than the lease duration");
        var zeroHeartbeat = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Worker:HeartbeatSeconds"] = "0" }).Build();
        Should.Throw<InvalidOperationException>(() => WorkerLeasePolicy.FromConfiguration(zeroHeartbeat))
            .Message.ShouldContain("between 1 and 86400");
    }

    [Fact]
    public async Task Structured_service_records_one_llm_call_and_cost_when_an_http_retry_succeeds()
    {
        var handler = new RecordingHttpHandler()
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueJson(LlmTestHelpers.OpenAiResponse(LlmTestHelpers.ValidClassificationJson, promptTokens: 10, completionTokens: 5));
        var options = OpenAiOptions(maxRetries: 1, baseDelayMs: 0);
        options.Pricing["gpt-test"] = new LlmModelPrice { InputPerMillionUsd = 1_000_000m, OutputPerMillionUsd = 2_000_000m };
        var client = new OpenAiCompatibleLlmClient(new HttpClient(handler), options, TimeProvider.System);
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);

        var result = await service.CompleteAsync<LlmClassification>(LlmTestHelpers.ClassificationRequest());

        result.Success.ShouldBeTrue();
        handler.Requests.Count.ShouldBe(2, "the transient HTTP failure was retried once inside the provider client");
        var record = recorder.Records.ShouldHaveSingleItem("a retried HTTP call is one billable LLM call, never two cost records");
        record.Status.ShouldBe(LlmCallStatuses.Ok);
        record.PromptTokens.ShouldBe(10);
        record.CompletionTokens.ShouldBe(5);
        record.CostUsd.ShouldBe(20m);
    }

    [Fact]
    public async Task OpenAi_client_circuit_breaker_opens_and_recovers_after_cooldown()
    {
        var time = new RecordingResilienceTimeProvider(Start);
        var logger = new CapturingLogger<OpenAiCompatibleLlmClient>();
        var handler = new RecordingHttpHandler()
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueJson(LlmTestHelpers.OpenAiResponse("""{"ok":true}"""))
            .EnqueueJson(LlmTestHelpers.OpenAiResponse("""{"ok":true}"""));
        var options = OpenAiOptions(maxRetries: 0, threshold: 2, breakSeconds: 30);
        var client = new OpenAiCompatibleLlmClient(new HttpClient(handler), options, time, logger);
        var request = LlmTestHelpers.Request(LlmOutputSchemas.Classification);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var failure = await Should.ThrowAsync<LlmProviderException>(() => client.CompleteAsync(request));
            failure.ErrorCode.ShouldBe(LlmFailureCodes.ProviderUnavailable);
        }
        handler.Requests.Count.ShouldBe(2);
        logger.Entries.ShouldContain(entry => entry.Message.Contains("opened after 2 consecutive transient failures"));

        var open = await Should.ThrowAsync<LlmProviderException>(() => client.CompleteAsync(request));
        open.ErrorCode.ShouldBe(LlmFailureCodes.ProviderUnavailable);
        open.Message.ShouldContain("circuit breaker is open");
        handler.Requests.Count.ShouldBe(2);

        time.Advance(TimeSpan.FromSeconds(30));
        var recovered = await client.CompleteAsync(request);
        recovered.Content.ShouldBe("""{"ok":true}""");
        handler.Requests.Count.ShouldBe(3);
        logger.Entries.ShouldContain(entry => entry.Message.Contains("half-open"));
        logger.Entries.ShouldContain(entry => entry.Message.Contains("closed after a successful call"));

        var next = await client.CompleteAsync(request);
        next.Content.ShouldBe("""{"ok":true}""");
        handler.Requests.Count.ShouldBe(4);
    }

    [Fact]
    public async Task OpenAi_client_retries_with_jittered_exponential_backoff()
    {
        var time = new RecordingResilienceTimeProvider(Start);
        var handler = new RecordingHttpHandler()
            .EnqueueStatus(HttpStatusCode.InternalServerError)
            .EnqueueStatus(HttpStatusCode.BadGateway)
            .EnqueueJson(LlmTestHelpers.OpenAiResponse("""{"ok":true}"""));
        var options = OpenAiOptions(maxRetries: 2, baseDelayMs: 200);
        var client = new OpenAiCompatibleLlmClient(new HttpClient(handler), options, time);

        var completion = await client.CompleteAsync(LlmTestHelpers.Request(LlmOutputSchemas.Classification));

        completion.Content.ShouldBe("""{"ok":true}""");
        handler.Requests.Count.ShouldBe(3);
        time.Delays.Count.ShouldBe(2);
        time.Delays[0].TotalMilliseconds.ShouldBeGreaterThanOrEqualTo(150);
        time.Delays[0].TotalMilliseconds.ShouldBeLessThanOrEqualTo(250);
        time.Delays[1].TotalMilliseconds.ShouldBeGreaterThanOrEqualTo(300);
        time.Delays[1].TotalMilliseconds.ShouldBeLessThanOrEqualTo(500);
    }

    [Fact]
    public async Task Structured_service_maps_provider_http_outage_to_provider_unavailable_and_records_error()
    {
        var handler = new RecordingHttpHandler()
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""");
        var options = OpenAiOptions(maxRetries: 2, baseDelayMs: 0);
        var client = new OpenAiCompatibleLlmClient(new HttpClient(handler), options, TimeProvider.System);
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);

        var result = await service.CompleteAsync<LlmClassification>(LlmTestHelpers.ClassificationRequest());

        result.Success.ShouldBeFalse();
        result.FailureCode.ShouldBe(LlmFailureCodes.ProviderUnavailable);
        handler.Requests.Count.ShouldBe(3);
        recorder.Records.ShouldHaveSingleItem();
        recorder.Records[0].Status.ShouldBe(LlmCallStatuses.Error);
        recorder.Records[0].Provider.ShouldBe(LlmProviders.OpenAiCompatible);
    }

    [Fact]
    public async Task Fallback_client_uses_fallback_after_transient_primary_failure_and_attributes_provider()
    {
        var primary = new StubLlmClient("primary", _ => throw new LlmProviderException(LlmFailureCodes.ProviderUnavailable, "primary down"));
        var fallback = new StubLlmClient("fallback", _ => new LlmCompletion(
            "fallback-model", LlmTestHelpers.ValidClassificationJson, 12, 6, 4, "fallback"));
        var client = new FallbackLlmClient(primary, fallback);
        var recorder = new RecordingLlmCallRecorder();
        var options = new LlmOptions
        {
            Provider = "primary",
            Pricing = new Dictionary<string, LlmModelPrice>(StringComparer.OrdinalIgnoreCase)
            {
                ["fallback-model"] = new() { InputPerMillionUsd = 1m, OutputPerMillionUsd = 2m }
            }
        };
        var service = LlmTestHelpers.CreateService(client, recorder, options);

        var result = await service.CompleteAsync<LlmClassification>(LlmTestHelpers.ClassificationRequest());

        result.Success.ShouldBeTrue();
        result.Provider.ShouldBe("fallback");
        result.Model.ShouldBe("fallback-model");
        primary.Calls.ShouldBe(1);
        fallback.Calls.ShouldBe(1);
        recorder.Records.ShouldHaveSingleItem().Provider.ShouldBe("fallback");
    }

    [Fact]
    public async Task Fallback_client_does_not_mask_permanent_primary_errors()
    {
        var primary = new StubLlmClient("primary", _ => throw new LlmProviderException(LlmFailureCodes.ProviderError, "unauthorized"));
        var fallback = new StubLlmClient("fallback", _ => new LlmCompletion("fallback-model", "{}", 1, 1, 0));
        var client = new FallbackLlmClient(primary, fallback);

        var exception = await Should.ThrowAsync<LlmProviderException>(
            () => client.CompleteAsync(LlmTestHelpers.Request(LlmOutputSchemas.Classification)));

        exception.ErrorCode.ShouldBe(LlmFailureCodes.ProviderError);
        primary.Calls.ShouldBe(1);
        fallback.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Fallback_client_reports_provider_unavailable_when_both_providers_fail_transiently()
    {
        var primary = new StubLlmClient("primary", _ => throw new LlmProviderException(LlmFailureCodes.ProviderTimeout, "primary timeout"));
        var fallback = new StubLlmClient("fallback", _ => throw new LlmProviderException(LlmFailureCodes.ProviderUnavailable, "fallback down"));
        var client = new FallbackLlmClient(primary, fallback);

        var exception = await Should.ThrowAsync<LlmProviderException>(
            () => client.CompleteAsync(LlmTestHelpers.Request(LlmOutputSchemas.Classification)));

        exception.ErrorCode.ShouldBe(LlmFailureCodes.ProviderUnavailable);
        exception.Message.ShouldContain("primary");
        exception.Message.ShouldContain("fallback");
        primary.Calls.ShouldBe(1);
        fallback.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Fallback_client_with_http_handlers_uses_fallback_handler_after_primary_retries_are_exhausted()
    {
        var primaryHandler = new RecordingHttpHandler()
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""");
        var fallbackHandler = new RecordingHttpHandler()
            .EnqueueJson(LlmTestHelpers.OpenAiResponse("""{"ok":true}""", model: "fallback-model"));
        var options = OpenAiOptions(maxRetries: 2, baseDelayMs: 0);
        var primary = new OpenAiCompatibleLlmClient(new HttpClient(primaryHandler), options, TimeProvider.System);
        var fallback = new OpenAiCompatibleLlmClient(new HttpClient(fallbackHandler), options, TimeProvider.System);
        var client = new FallbackLlmClient(primary, fallback);

        var completion = await client.CompleteAsync(LlmTestHelpers.Request(LlmOutputSchemas.Classification));

        completion.Content.ShouldBe("""{"ok":true}""");
        completion.Model.ShouldBe("fallback-model");
        completion.Provider.ShouldBe(LlmProviders.OpenAiCompatible);
        primaryHandler.Requests.Count.ShouldBe(3);
        fallbackHandler.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Connector_retries_with_jittered_exponential_backoff()
    {
        var time = new RecordingResilienceTimeProvider(Start);
        var handler = new SequenceStatusHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var connector = CreateConnector(handler, time, maxRetries: 2, retryBaseDelayMs: 100);

        using var response = await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, "customers"));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        handler.RequestCount.ShouldBe(3);
        time.Delays.Count.ShouldBe(2);
        time.Delays[0].TotalMilliseconds.ShouldBeGreaterThanOrEqualTo(50);
        time.Delays[0].TotalMilliseconds.ShouldBeLessThanOrEqualTo(150);
        time.Delays[1].TotalMilliseconds.ShouldBeGreaterThanOrEqualTo(100);
        time.Delays[1].TotalMilliseconds.ShouldBeLessThanOrEqualTo(300);
    }

    [Fact]
    public async Task Connector_circuit_breaker_opens_skips_http_and_recovers_after_cooldown()
    {
        var time = new RecordingResilienceTimeProvider(Start);
        var logger = new CapturingLogger<object>();
        var breaker = new CircuitBreaker("connector:crm", new CircuitBreakerOptions(2, TimeSpan.FromSeconds(30)), time, logger);
        var handler = new SequenceStatusHandler(
            HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.OK, HttpStatusCode.OK);
        var options = new ConnectorOptions(
            "crm", new Uri("https://connector.example.test/"), TimeSpan.FromSeconds(2),
            MaxRetries: 1, CircuitBreakerFailureThreshold: 2,
            CircuitBreakerBreakDuration: TimeSpan.FromSeconds(30), RetryBaseDelayMs: 0);
        var connector = new ConnectorHttpClient(
            options,
            new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
            new ConnectorAddressGuard(new TestStaticResolver(IPAddress.Parse("8.8.8.8"))),
            breaker,
            time);

        using (var first = await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, "customers")))
            first.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        handler.RequestCount.ShouldBe(2);
        using (var second = await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, "customers")))
            second.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        handler.RequestCount.ShouldBe(4);

        var open = await Should.ThrowAsync<HttpRequestException>(
            async () => await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, "customers")));
        open.Message.ShouldContain("circuit breaker is open");
        handler.RequestCount.ShouldBe(4);
        logger.Entries.ShouldContain(entry => entry.Message.Contains("opened after 2 consecutive transient failures"));

        time.Advance(TimeSpan.FromSeconds(30));
        using (var recovered = await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, "customers")))
            recovered.StatusCode.ShouldBe(HttpStatusCode.OK);
        handler.RequestCount.ShouldBe(5);
        using (var next = await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, "customers")))
            next.StatusCode.ShouldBe(HttpStatusCode.OK);
        handler.RequestCount.ShouldBe(6);
        logger.Entries.ShouldContain(entry => entry.Message.Contains("closed after a successful call"));
    }

    [Fact]
    public async Task Orchestrator_escalates_openai_http_outage_with_provider_unavailable_note()
    {
        var handler = new RecordingHttpHandler()
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""")
            .EnqueueStatus(HttpStatusCode.ServiceUnavailable, """{"error":"down"}""");
        var options = OpenAiOptions(maxRetries: 2, baseDelayMs: 0);
        var client = new OpenAiCompatibleLlmClient(new HttpClient(handler), options, TimeProvider.System);
        await using var harness = new OrchestratorHarness(llmClient: client);

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-openai-outage");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe("provider_unavailable");
        handler.Requests.Count.ShouldBe(3);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[0].Error.ShouldBe("provider_unavailable");
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        var execution = await harness.ExecutionAsync(result.ExecutionId);
        execution.Error.ShouldBe("provider_unavailable");
        var call = await harness.Db.LlmCalls.SingleAsync(row => row.ExecutionId == result.ExecutionId);
        call.Status.ShouldBe(LlmCallStatuses.Error);
        call.Provider.ShouldBe(LlmProviders.OpenAiCompatible);
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
        var note = harness.Tools.Calls.Single(row => row.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("provider_unavailable");
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == "provider_unavailable");
    }

    private static LlmOptions OpenAiOptions(int maxRetries = 0, int baseDelayMs = 0, int threshold = 5, int breakSeconds = 30, int timeoutSeconds = 5) => new()
    {
        Provider = LlmProviders.OpenAiCompatible,
        BaseUrl = "https://llm.example.test/v1/",
        ApiKey = "test-key",
        Model = "gpt-test",
        TimeoutSeconds = timeoutSeconds,
        MaxRetries = maxRetries,
        RetryBaseDelayMs = baseDelayMs,
        CircuitBreakerFailureThreshold = threshold,
        CircuitBreakerBreakSeconds = breakSeconds
    };

    private static ConnectorHttpClient CreateConnector(
        HttpMessageHandler handler, TimeProvider time, int maxRetries = 2, int retryBaseDelayMs = 100)
    {
        var options = new ConnectorOptions(
            "crm", new Uri("https://connector.example.test/"), TimeSpan.FromSeconds(2),
            MaxRetries: maxRetries, RetryBaseDelayMs: retryBaseDelayMs);
        return new ConnectorHttpClient(
            options,
            new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
            new ConnectorAddressGuard(new TestStaticResolver(IPAddress.Parse("8.8.8.8"))),
            timeProvider: time);
    }

    private sealed class StubLlmClient(string provider, Func<LlmRequest, LlmCompletion> complete) : ILlmClient
    {
        public string Provider => provider;
        public int Calls { get; private set; }

        public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(complete(request));
        }
    }

    private sealed class TestStaticResolver(IPAddress address) : IConnectorDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => Task.FromResult(new[] { address });
    }

    private sealed class SequenceStatusHandler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var status = statuses[Math.Min(RequestCount, statuses.Length - 1)];
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}

/// <summary>
/// TimeProvider double for deterministic circuit breaker cooldowns and retry backoff assertions.
/// Timers created by Task.Delay are recorded and then completed immediately so tests do not wait.
/// </summary>
internal sealed class RecordingResilienceTimeProvider(DateTimeOffset start) : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now = start;
    public List<TimeSpan> Delays { get; } = [];

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) return _now;
    }

    public void Advance(TimeSpan duration)
    {
        lock (_gate) _now += duration;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new RecordingTimer(this, callback, state);
        if (dueTime != Timeout.InfiniteTimeSpan) timer.Change(dueTime, period);
        return timer;
    }

    private void Schedule(RecordingTimer timer, TimeSpan dueTime)
    {
        if (dueTime == Timeout.InfiniteTimeSpan || timer.Recorded) return;
        timer.Recorded = true;
        lock (_gate) Delays.Add(dueTime);
        ThreadPool.QueueUserWorkItem(_ => timer.Fire());
    }

    private sealed class RecordingTimer(RecordingResilienceTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public bool Recorded;
        private int _disposed;
        private int _fired;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (_disposed != 0) return false;
            owner.Schedule(this, dueTime);
            return true;
        }

        public void Fire()
        {
            if (_disposed != 0 || Interlocked.Exchange(ref _fired, 1) != 0) return;
            callback(state);
        }

        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
