using System.Text.Json;
using TokenGate.Core.Caching;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Tokens;

namespace TokenGate.Api.Endpoints;

/// <summary>
/// OpenAI-compatible embeddings endpoint. The gateway forwards the request to its configured
/// embedder (deterministic mock or an OpenAI-compatible provider) and returns the standard
/// <c>list</c> envelope, including token usage.
/// </summary>
public static class EmbeddingsEndpoints
{
    private const int MaximumInputs = 64;

    public static IEndpointRouteBuilder MapEmbeddingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/embeddings", async (
            EmbeddingRequest request,
            IEmbedder embedder,
            CancellationToken cancellationToken) =>
        {
            var inputs = ReadInputs(request);
            if (string.IsNullOrWhiteSpace(request.Model))
            {
                throw GatewayException.InvalidRequest(
                    "The 'model' field is required.",
                    "model",
                    "model_required");
            }

            if (inputs.Count == 0)
            {
                throw GatewayException.InvalidRequest(
                    "The 'input' field must contain at least one non-empty string.",
                    "input",
                    "input_required");
            }

            if (inputs.Count > MaximumInputs)
            {
                throw GatewayException.InvalidRequest(
                    $"At most {MaximumInputs} inputs are supported per request.",
                    "input",
                    "unsupported_parameter");
            }

            var data = new List<EmbeddingData>(inputs.Count);
            var tokens = 0;
            for (var index = 0; index < inputs.Count; index++)
            {
                var vector = await embedder.EmbedAsync(inputs[index], cancellationToken);
                data.Add(new EmbeddingData
                {
                    Index = index,
                    Embedding = Shape(vector, request.Dimensions)
                });
                tokens += TokenEstimator.Estimate(inputs[index]);
            }

            return Results.Json(new EmbeddingResponse
            {
                Model = request.Model,
                Data = data,
                Usage = new EmbeddingUsage
                {
                    PromptTokens = tokens,
                    TotalTokens = tokens
                }
            }, JsonDefaults.Api);
        });

        return app;
    }

    private static List<string> ReadInputs(EmbeddingRequest request)
    {
        if (request.Input is not { } input)
        {
            return [];
        }

        if (input.ValueKind == JsonValueKind.String)
        {
            var value = input.GetString();
            return string.IsNullOrWhiteSpace(value) ? [] : [value];
        }

        if (input.ValueKind != JsonValueKind.Array)
        {
            throw GatewayException.InvalidRequest(
                "The 'input' field must be a string or an array of strings; token arrays are not supported.",
                "input",
                "unsupported_parameter");
        }

        var values = new List<string>();
        foreach (var item in input.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw GatewayException.InvalidRequest(
                    "The 'input' field must be a string or an array of strings; token arrays are not supported.",
                    "input",
                    "unsupported_parameter");
            }

            var value = item.GetString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                values.Add(value);
            }
        }

        return values;
    }

    /// <summary>
    /// Matches the OpenAI <c>dimensions</c> behaviour by truncating and renormalizing a larger
    /// vector, or zero-padding a smaller one. The deterministic embedder is fixed-size, so this
    /// keeps clients that request a smaller vector working without pretending it is a different
    /// model.
    /// </summary>
    private static float[] Shape(float[] vector, int? dimensions)
    {
        if (dimensions is not { } requested || requested <= 0 || requested == vector.Length)
        {
            return vector;
        }

        var result = new float[requested];
        Array.Copy(vector, result, Math.Min(vector.Length, requested));
        double norm = 0d;
        foreach (var value in result)
        {
            norm += value * (double)value;
        }

        if (norm <= 0d)
        {
            return result;
        }

        var scale = (float)(1d / Math.Sqrt(norm));
        for (var index = 0; index < result.Length; index++)
        {
            result[index] *= scale;
        }

        return result;
    }
}
