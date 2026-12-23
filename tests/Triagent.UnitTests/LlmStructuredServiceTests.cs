using Microsoft.Extensions.Logging;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Infrastructure.Llm;
using Xunit;

namespace Triagent.UnitTests;

public sealed class LlmStructuredServiceTests
{
    [Fact]
    public async Task Successful_call_records_ok_row_with_cost_hash_and_prompt_version()
    {
        var client = new ScriptedMockLlmClient();
        client.Enqueue(LlmTestHelpers.ValidClassificationJson, 1000, 500, "gpt-test");
        var options = LlmTestHelpers.PricedOptions("gpt-test");
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);
        var request = LlmTestHelpers.ClassificationRequest("Where is my order?");
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var result = await service.CompleteAsync<LlmClassification>(request);

        result.Success.ShouldBeTrue();
        result.FailureCode.ShouldBeNull();
        result.Error.ShouldBeNull();
        result.Provider.ShouldBe(LlmProviders.ScriptedMock);
        result.Model.ShouldBe("gpt-test");
        var value = result.Value;
        value.ShouldNotBeNull();
        value.Category.ShouldBe("order_status");
        value.Priority.ShouldBe("normal");
        value.Sentiment.ShouldBe("neutral");
        value.Language.ShouldBe("en");
        value.Confidence.ShouldBe(0.9);
        value.Summary.ShouldBe("Where is my order?");
        value.NeedsHumanReason.ShouldBeNull();

        result.Calls.Count.ShouldBe(1);
        result.Calls[0].Status.ShouldBe(LlmCallStatuses.Ok);
        result.Calls[0].PromptTokens.ShouldBe(1000);
        result.Calls[0].CompletionTokens.ShouldBe(500);
        result.Calls[0].CostUsd.ShouldBe(0.002m);
        result.Calls[0].PricingConfigured.ShouldBeTrue();

        recorder.Records.Count.ShouldBe(1);
        var record = recorder.Records[0];
        record.Id.ShouldBe(result.Calls[0].Id);
        record.TenantId.ShouldBe(LlmTestHelpers.TenantId);
        record.ExecutionId.ShouldBe(LlmTestHelpers.ExecutionId);
        record.StepId.ShouldBe(LlmTestHelpers.StepId);
        record.Purpose.ShouldBe(LlmPurposes.Classify);
        record.Provider.ShouldBe(LlmProviders.ScriptedMock);
        record.Model.ShouldBe("gpt-test");
        record.PromptVersion.ShouldBe(LlmPromptVersions.ClassifyV1);
        record.PromptTokens.ShouldBe(1000);
        record.CompletionTokens.ShouldBe(500);
        record.CostUsd.ShouldBe(0.002m);
        record.Status.ShouldBe(LlmCallStatuses.Ok);
        record.PromptText.ShouldBeNull();
        record.ResponseText.ShouldBeNull();
        record.PricingConfigured.ShouldBeTrue();
        record.CreatedAt.ShouldBeGreaterThanOrEqualTo(before);
        record.CreatedAt.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow.AddSeconds(1));
        record.PromptRedactedHash.Length.ShouldBe(64);
        record.PromptRedactedHash.ShouldBe(LlmPromptRedactor.Hash(
            LlmPromptRedactor.BuildRedactedPrompt(request.SystemPrompt, request.Messages)));
    }

    [Fact]
    public async Task Store_prompts_records_redacted_prompt_and_response_and_matching_hash()
    {
        const string response = """{"category":"order_status","priority":"normal","sentiment":"neutral","language":"en","confidence":0.9,"summary":"Contact alice@example.test","needs_human_reason":null}""";
        var client = new ScriptedMockLlmClient();
        client.Enqueue(response, 10, 5, "gpt-test");
        var options = LlmTestHelpers.PricedOptions("gpt-test");
        options.StorePrompts = true;
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);
        var request = LlmTestHelpers.ClassificationRequest("Email alice@example.test or call 555-123-4567. Where is my order?");

        var result = await service.CompleteAsync<LlmClassification>(request);

        result.Success.ShouldBeTrue();
        var record = recorder.Records[0];
        var promptText = record.PromptText;
        promptText.ShouldNotBeNull();
        promptText.ShouldNotContain("alice@example.test");
        promptText.ShouldNotContain("555-123-4567");
        promptText.ShouldContain("<email>");
        promptText.ShouldContain("<phone>");
        var responseText = record.ResponseText;
        responseText.ShouldNotBeNull();
        responseText.ShouldNotContain("alice@example.test");
        responseText.ShouldContain("<email>");
        record.PromptRedactedHash.ShouldBe(LlmPromptRedactor.Hash(promptText));
    }

    [Fact]
    public async Task Invalid_output_is_repaired_once_and_both_attempts_are_recorded()
    {
        var client = new ScriptedMockLlmClient();
        client.Enqueue(LlmTestHelpers.InvalidClassificationJson, 10, 5, "gpt-test");
        client.Enqueue(LlmTestHelpers.ValidClassificationJson, 12, 6, "gpt-test");
        var options = LlmTestHelpers.PricedOptions("gpt-test");
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);
        var request = LlmTestHelpers.ClassificationRequest("Where is my order?");

        var result = await service.CompleteAsync<LlmClassification>(request);

        result.Success.ShouldBeTrue();
        result.FailureCode.ShouldBeNull();
        var value = result.Value;
        value.ShouldNotBeNull();
        value.Category.ShouldBe("order_status");
        result.Calls.Count.ShouldBe(2);
        result.Calls[0].Status.ShouldBe(LlmCallStatuses.InvalidOutput);
        result.Calls[0].CostUsd.ShouldBe(0.00002m);
        result.Calls[1].Status.ShouldBe(LlmCallStatuses.Ok);
        result.Calls[1].CostUsd.ShouldBe(0.000024m);
        recorder.Records.Count.ShouldBe(2);
        recorder.Records[0].Status.ShouldBe(LlmCallStatuses.InvalidOutput);
        recorder.Records[1].Status.ShouldBe(LlmCallStatuses.Ok);
        recorder.Records[0].Id.ShouldBe(result.Calls[0].Id);
        recorder.Records[1].Id.ShouldBe(result.Calls[1].Id);
        recorder.Records[0].PromptRedactedHash.ShouldNotBe(recorder.Records[1].PromptRedactedHash);

        client.Requests.Count.ShouldBe(2);
        var repairRequest = client.Requests[1];
        repairRequest.Purpose.ShouldBe(LlmPurposes.Classify);
        repairRequest.PromptVersion.ShouldBe(LlmPromptVersions.ClassifyV1);
        repairRequest.SystemPrompt.ShouldBe(request.SystemPrompt);
        repairRequest.Messages.Count.ShouldBe(3);
        repairRequest.Messages[0].Role.ShouldBe("user");
        repairRequest.Messages[1].Role.ShouldBe("assistant");
        repairRequest.Messages[1].Content.ShouldBe(LlmTestHelpers.InvalidClassificationJson);
        repairRequest.Messages[2].Role.ShouldBe("user");
        repairRequest.Messages[2].Content.ShouldContain("previous response was invalid");
        repairRequest.Messages[2].Content.ShouldContain("$.category");
        repairRequest.Messages[2].Content.ShouldContain("allowed values");
    }

    [Fact]
    public async Task Second_invalid_output_returns_invalid_output_failure_with_two_rows()
    {
        var client = new ScriptedMockLlmClient();
        client.Enqueue(LlmTestHelpers.InvalidClassificationJson, 10, 5, "gpt-test");
        client.Enqueue(LlmTestHelpers.InvalidClassificationJson, 11, 6, "gpt-test");
        var options = LlmTestHelpers.PricedOptions("gpt-test");
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);

        var result = await service.CompleteAsync<LlmClassification>(LlmTestHelpers.ClassificationRequest());

        result.Success.ShouldBeFalse();
        result.Value.ShouldBeNull();
        result.FailureCode.ShouldBe(LlmFailureCodes.InvalidOutput);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("$.category");
        result.Calls.Count.ShouldBe(2);
        result.Calls.ShouldAllBe(call => call.Status == LlmCallStatuses.InvalidOutput);
        recorder.Records.Count.ShouldBe(2);
        recorder.Records.ShouldAllBe(record => record.Status == LlmCallStatuses.InvalidOutput);
        client.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Provider_failure_returns_failure_code_and_records_error_row()
    {
        var client = new ScriptedMockLlmClient();
        client.EnqueueFailure(LlmFailureCodes.ProviderUnavailable, "provider offline");
        var options = LlmTestHelpers.PricedOptions("gpt-test");
        options.Model = "gpt-test";
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);

        var result = await service.CompleteAsync<LlmClassification>(LlmTestHelpers.ClassificationRequest());

        result.Success.ShouldBeFalse();
        result.Value.ShouldBeNull();
        result.FailureCode.ShouldBe(LlmFailureCodes.ProviderUnavailable);
        result.Error.ShouldBe("provider offline");
        result.Provider.ShouldBe(LlmProviders.ScriptedMock);
        result.Model.ShouldBe("gpt-test");
        result.Calls.Count.ShouldBe(1);
        result.Calls[0].Status.ShouldBe(LlmCallStatuses.Error);
        result.Calls[0].PromptTokens.ShouldBe(0);
        result.Calls[0].CompletionTokens.ShouldBe(0);
        result.Calls[0].CostUsd.ShouldBe(0m);
        recorder.Records.Count.ShouldBe(1);
        var record = recorder.Records[0];
        record.Status.ShouldBe(LlmCallStatuses.Error);
        record.Model.ShouldBe("gpt-test");
        record.PromptVersion.ShouldBe(LlmPromptVersions.ClassifyV1);
        record.PromptTokens.ShouldBe(0);
        record.CompletionTokens.ShouldBe(0);
        record.CostUsd.ShouldBe(0m);
        record.PromptText.ShouldBeNull();
        record.ResponseText.ShouldBeNull();
        record.PromptRedactedHash.Length.ShouldBe(64);
    }

    [Fact]
    public async Task Missing_price_logs_warning_and_records_zero_cost_with_unconfigured_flag()
    {
        var client = new ScriptedMockLlmClient();
        client.Enqueue(LlmTestHelpers.ValidClassificationJson, 100, 50, "mystery-model");
        var options = new LlmOptions { Provider = LlmProviders.ScriptedMock, StorePrompts = false };
        var recorder = new RecordingLlmCallRecorder();
        var logger = new CapturingLogger<StructuredLlmService>();
        var service = LlmTestHelpers.CreateService(client, recorder, options, logger);

        var result = await service.CompleteAsync<LlmClassification>(LlmTestHelpers.ClassificationRequest());

        result.Success.ShouldBeTrue();
        result.Calls[0].CostUsd.ShouldBe(0m);
        result.Calls[0].PricingConfigured.ShouldBeFalse();
        var record = recorder.Records[0];
        record.Model.ShouldBe("mystery-model");
        record.CostUsd.ShouldBe(0m);
        record.PricingConfigured.ShouldBeFalse();
        logger.Entries.ShouldContain(entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.Contains("pricing not configured", StringComparison.Ordinal) &&
            entry.Message.Contains("mystery-model", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Heuristic_mock_pipeline_produces_valid_classification_and_ok_row()
    {
        var client = new HeuristicMockLlmClient();
        var recorder = new RecordingLlmCallRecorder();
        var options = new LlmOptions { Provider = LlmProviders.HeuristicMock, StorePrompts = false };
        var service = LlmTestHelpers.CreateService(client, recorder, options);
        const string payload = """{"ticket":{"id":"t-1","subject":"Where is my order?","body":"Where is my order? It has been a week."}}""";

        var result = await service.CompleteAsync<LlmClassification>(LlmTestHelpers.ClassificationRequest(payload));

        result.Success.ShouldBeTrue();
        var value = result.Value;
        value.ShouldNotBeNull();
        value.Category.ShouldBe("order_status");
        var record = recorder.Records[0];
        record.Status.ShouldBe(LlmCallStatuses.Ok);
        record.Provider.ShouldBe(LlmProviders.HeuristicMock);
        record.Model.ShouldBe("heuristic-mock");
        record.PromptTokens.ShouldBe(0);
        record.CompletionTokens.ShouldBe(0);
        record.CostUsd.ShouldBe(0m);
        record.PricingConfigured.ShouldBeFalse();
        record.PromptVersion.ShouldBe(LlmPromptVersions.ClassifyV1);
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_before_calling_the_provider()
    {
        var client = new ScriptedMockLlmClient();
        var recorder = new RecordingLlmCallRecorder();
        var options = new LlmOptions { Provider = LlmProviders.ScriptedMock };
        var service = LlmTestHelpers.CreateService(client, recorder, options);
        var valid = LlmTestHelpers.ClassificationRequest();

        await Should.ThrowAsync<ArgumentException>(() => service.CompleteAsync<LlmClassification>(valid with { Purpose = "bogus" }));
        await Should.ThrowAsync<ArgumentException>(() => service.CompleteAsync<LlmClassification>(valid with { TenantId = Guid.Empty }));
        await Should.ThrowAsync<ArgumentException>(() => service.CompleteAsync<LlmClassification>(valid with { ExecutionId = Guid.Empty }));
        await Should.ThrowAsync<ArgumentException>(() => service.CompleteAsync<LlmClassification>(valid with { CorrelationId = " " }));
        await Should.ThrowAsync<ArgumentException>(() => service.CompleteAsync<LlmClassification>(valid with { PromptVersion = "" }));
        await Should.ThrowAsync<ArgumentException>(() => service.CompleteAsync<LlmClassification>(valid with { Messages = [] }));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => service.CompleteAsync<LlmClassification>(valid with { Temperature = 2.5 }));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => service.CompleteAsync<LlmClassification>(valid with { MaxTokens = 0 }));
        await Should.ThrowAsync<ArgumentException>(() => service.CompleteAsync<LlmClassification>(
            valid with { ResponseSchema = new LlmResponseSchema("", "{}") }));

        client.Requests.ShouldBeEmpty();
        recorder.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task MaxAttempts_one_returns_invalid_output_after_a_single_call_without_repair()
    {
        var client = new ScriptedMockLlmClient();
        client.Enqueue(LlmTestHelpers.InvalidClassificationJson, 10, 5, "gpt-test");
        var options = LlmTestHelpers.PricedOptions("gpt-test");
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);

        var result = await service.CompleteAsync<LlmClassification>(
            LlmTestHelpers.ClassificationRequest() with { MaxAttempts = 1 });

        result.Success.ShouldBeFalse();
        result.Value.ShouldBeNull();
        result.FailureCode.ShouldBe(LlmFailureCodes.InvalidOutput);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("$.category");
        result.Calls.Count.ShouldBe(1);
        result.Calls[0].Status.ShouldBe(LlmCallStatuses.InvalidOutput);
        client.Requests.Count.ShouldBe(1);
        client.Requests[0].Messages.Count.ShouldBe(1);
        recorder.Records.Count.ShouldBe(1);
        recorder.Records[0].Status.ShouldBe(LlmCallStatuses.InvalidOutput);
    }

    [Fact]
    public async Task MaxAttempts_explicit_two_still_repairs_once()
    {
        var client = new ScriptedMockLlmClient();
        client.Enqueue(LlmTestHelpers.InvalidClassificationJson, 10, 5, "gpt-test");
        client.Enqueue(LlmTestHelpers.ValidClassificationJson, 12, 6, "gpt-test");
        var options = LlmTestHelpers.PricedOptions("gpt-test");
        var recorder = new RecordingLlmCallRecorder();
        var service = LlmTestHelpers.CreateService(client, recorder, options);

        var result = await service.CompleteAsync<LlmClassification>(
            LlmTestHelpers.ClassificationRequest() with { MaxAttempts = 2 });

        result.Success.ShouldBeTrue();
        result.FailureCode.ShouldBeNull();
        result.Calls.Count.ShouldBe(2);
        result.Calls[0].Status.ShouldBe(LlmCallStatuses.InvalidOutput);
        result.Calls[1].Status.ShouldBe(LlmCallStatuses.Ok);
        client.Requests.Count.ShouldBe(2);
        client.Requests[1].Messages.Count.ShouldBe(3);
        client.Requests[1].Messages[2].Content.ShouldContain("previous response was invalid");
        recorder.Records.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Out_of_range_MaxAttempts_is_rejected_before_calling_the_provider()
    {
        var client = new ScriptedMockLlmClient();
        var recorder = new RecordingLlmCallRecorder();
        var options = new LlmOptions { Provider = LlmProviders.ScriptedMock };
        var service = LlmTestHelpers.CreateService(client, recorder, options);
        var valid = LlmTestHelpers.ClassificationRequest();

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => service.CompleteAsync<LlmClassification>(
            valid with { MaxAttempts = 0 }));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => service.CompleteAsync<LlmClassification>(
            valid with { MaxAttempts = 3 }));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => service.CompleteAsync<LlmClassification>(
            valid with { MaxAttempts = -1 }));

        client.Requests.ShouldBeEmpty();
        recorder.Records.ShouldBeEmpty();
    }
}
