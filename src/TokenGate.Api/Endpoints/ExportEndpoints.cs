using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Persistence;
using TokenGate.Persistence.Admin;
using TokenGate.Persistence.Entities;

namespace TokenGate.Api.Endpoints;

/// <summary>
/// CSV and JSON exports for the usage and request views. Request exports only ever contain
/// the redacted payload copy, never the raw prompt or response.
/// </summary>
public static class ExportEndpoints
{
    private const int MaxRequestRows = 10_000;

    public static IEndpointRouteBuilder MapExportEndpoints(this IEndpointRouteBuilder app)
    {
        var export = app.MapGroup("/admin/v1/export");
        export.MapGet("/usage", ExportUsageAsync);
        export.MapGet("/requests", ExportRequestsAsync);
        return app;
    }

    private static async Task<IResult> ExportUsageAsync(
        HttpContext context,
        AdminQueryService queries,
        CancellationToken cancellationToken)
    {
        var format = ParseFormat(context);
        if (format is null)
        {
            return UnsupportedFormat();
        }

        var filter = AdminEndpoints.ParseFilter(context);
        var view = context.Request.Query["view"].ToString().Trim().ToLowerInvariant();
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

        if (view == "timeseries")
        {
            var bucket = context.Request.Query["bucket"].ToString();
            if (string.IsNullOrWhiteSpace(bucket))
            {
                bucket = "hour";
            }

            var points = await queries.GetTimeSeriesAsync(filter, bucket, cancellationToken);
            var rows = points.Select(point => new object?[]
            {
                point.BucketStart,
                point.Requests,
                point.PromptTokens,
                point.CompletionTokens,
                point.CostUsd,
                point.CacheHits
            }).ToList();

            return format == "csv"
                ? Csv(
                    ["bucketStart", "requests", "promptTokens", "completionTokens", "costUsd", "cacheHits"],
                    rows,
                    $"tokengate-usage-{stamp}.csv")
                : Json(points, $"tokengate-usage-{stamp}.json");
        }

        var summary = await queries.GetSummaryAsync(filter, cancellationToken);
        var summaryRows = new List<object?[]>
        {
            new object?[]
            {
                filter.From,
                filter.To,
                summary.Requests,
                summary.PromptTokens,
                summary.CompletionTokens,
                summary.CostUsd,
                summary.CacheHits,
                summary.CacheHitRatio,
                summary.TokensSaved,
                summary.CostAvoidedUsd,
                summary.InternalRequests,
                summary.InternalCostUsd
            }
        };

        return format == "csv"
            ? Csv(
                [
                    "from", "to", "requests", "promptTokens", "completionTokens", "costUsd",
                    "cacheHits", "cacheHitRatio", "tokensSaved", "costAvoidedUsd",
                    "internalRequests", "internalCostUsd"
                ],
                summaryRows,
                $"tokengate-usage-{stamp}.csv")
            : Json(summary, $"tokengate-usage-{stamp}.json");
    }

    private static async Task<IResult> ExportRequestsAsync(
        HttpContext context,
        AdminQueryService queries,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var format = ParseFormat(context);
        if (format is null)
        {
            return UnsupportedFormat();
        }

        var filter = AdminEndpoints.ParseFilter(context);
        var limit = int.TryParse(
            context.Request.Query["limit"],
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var parsedLimit)
            ? Math.Clamp(parsedLimit, 1, MaxRequestRows)
            : MaxRequestRows;

        var records = await queries.GetRequestsForExportAsync(filter, limit, cancellationToken);
        var ids = records.Select(record => record.Id).ToArray();
        var payloads = ids.Length == 0
            ? new Dictionary<string, RequestPayloadEntity>(StringComparer.Ordinal)
            : await db.RequestPayloads
                .AsNoTracking()
                .Where(payload => ids.Contains(payload.RequestId))
                .ToDictionaryAsync(payload => payload.RequestId, StringComparer.Ordinal, cancellationToken);

        var rows = records.Select(record =>
        {
            payloads.TryGetValue(record.Id, out var payload);
            return new RequestExportRow(record, payload);
        }).ToList();

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        if (format == "json")
        {
            return Json(rows, $"tokengate-requests-{stamp}.json");
        }

        var csvRows = rows.Select(row => new object?[]
        {
            row.Id,
            row.TenantId,
            row.TeamId,
            row.KeyId,
            row.App,
            row.Feature,
            row.UserHash,
            row.Tags,
            row.ExperimentId,
            row.Variant,
            row.RequestedModel,
            row.ServedDeployment,
            row.RouteReason,
            row.FallbackFrom,
            row.CacheStatus,
            row.Similarity,
            row.Streamed,
            row.Internal,
            row.PromptTokens,
            row.CompletionTokens,
            row.CachedPromptTokens,
            row.TokensEstimated,
            row.TokensSaved,
            row.CostUsd,
            row.CostAvoidedUsd,
            row.LatencyMs,
            row.TtfbMs,
            row.StatusCode,
            row.ErrorCode,
            row.FinishReason,
            row.CreatedAt,
            row.RedactionCount,
            row.PromptRedacted,
            row.ResponseRedacted,
            row.PayloadExpiresAt
        }).ToList();

        return Csv(
            [
                "id", "tenantId", "teamId", "keyId", "app", "feature", "userHash", "tags",
                "experimentId", "variant", "requestedModel", "servedDeployment", "routeReason",
                "fallbackFrom", "cacheStatus", "similarity", "streamed", "internal",
                "promptTokens", "completionTokens", "cachedPromptTokens", "tokensEstimated",
                "tokensSaved", "costUsd", "costAvoidedUsd", "latencyMs", "ttfbMs", "statusCode",
                "errorCode", "finishReason", "createdAt", "redactionCount", "promptRedacted",
                "responseRedacted", "payloadExpiresAt"
            ],
            csvRows,
            $"tokengate-requests-{stamp}.csv");
    }

    private static IResult Csv(
        IReadOnlyList<string> headers,
        IReadOnlyList<object?[]> rows,
        string fileName)
    {
        var builder = new StringBuilder();
        AppendRow(builder, headers.Select(header => (object?)header).ToArray());
        foreach (var row in rows)
        {
            AppendRow(builder, row);
        }

        // A UTF-8 BOM keeps Excel from mangling non-ASCII redacted text.
        var bytes = Encoding.UTF8.GetBytes("\uFEFF" + builder.ToString());
        return Results.File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private static IResult Json<T>(T value, string fileName)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonDefaults.Api);
        return Results.File(bytes, "application/json; charset=utf-8", fileName);
    }

    private static void AppendRow(StringBuilder builder, IReadOnlyList<object?> values)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(Escape(Format(values[i])));
        }

        builder.Append("\r\n");
    }

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        DateTimeOffset timestamp => timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false",
        // Redacted prompt text is still untrusted input; keep spreadsheets from evaluating it.
        string text => text.Length > 0 && text[0] is '=' or '+' or '-' or '@' ? $"'{text}" : text,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty
    };

    private static string Escape(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;

    private static string? ParseFormat(HttpContext context)
    {
        var format = context.Request.Query["format"].ToString().Trim().ToLowerInvariant();
        return format is "csv" or "json" ? format : format.Length == 0 ? "csv" : null;
    }

    private static IResult UnsupportedFormat() =>
        Results.BadRequest(new { error = "unsupported_format", allowed = new[] { "csv", "json" } });

    private sealed record RequestExportRow(
        [property: JsonIgnore] RequestRecord Record,
        [property: JsonIgnore] RequestPayloadEntity? Payload)
    {
        public string Id => Record.Id;
        public string TenantId => Record.TenantId;
        public string? TeamId => Record.TeamId;
        public string KeyId => Record.KeyId;
        public string? App => Record.App;
        public string? Feature => Record.Feature;
        public string? UserHash => Record.UserHash;
        public string? Tags => Record.Tags;
        public string? ExperimentId => Record.ExperimentId;
        public string? Variant => Record.Variant;
        public string RequestedModel => Record.RequestedModel;
        public string? ServedDeployment => Record.ServedDeployment;
        public string? RouteReason => Record.RouteReason;
        public string? FallbackFrom => Record.FallbackFrom;
        public string CacheStatus => Record.CacheStatus;
        public double? Similarity => Record.Similarity;
        public bool Streamed => Record.Streamed;
        public bool Internal => Record.Internal;
        public int PromptTokens => Record.PromptTokens;
        public int CompletionTokens => Record.CompletionTokens;
        public int CachedPromptTokens => Record.CachedPromptTokens;
        public bool TokensEstimated => Record.TokensEstimated;
        public int TokensSaved => Record.TokensSaved;
        public decimal CostUsd => Record.CostUsd;
        public decimal CostAvoidedUsd => Record.CostAvoidedUsd;
        public int LatencyMs => Record.LatencyMs;
        public int? TtfbMs => Record.TtfbMs;
        public int StatusCode => Record.StatusCode;
        public string? ErrorCode => Record.ErrorCode;
        public string? FinishReason => Record.FinishReason;
        public DateTimeOffset CreatedAt => Record.CreatedAt;
        public int? RedactionCount => Payload?.RedactionCount;
        public string? PromptRedacted => Payload?.PromptRedacted;
        public string? ResponseRedacted => Payload?.ResponseRedacted;
        public DateTimeOffset? PayloadExpiresAt => Payload?.ExpiresAt;
    }
}
