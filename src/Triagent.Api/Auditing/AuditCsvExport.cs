using System.Globalization;
using System.Text;
using System.Text.Json;
using Triagent.Application.Auditing;

namespace Triagent.Api.Auditing;

/// <summary>
/// Builds the tenant-scoped CSV export for GET /audit-events/export. Reads through IAuditLog so the
/// same tenant query filter and filters as GET /audit-events apply. Cells are RFC 4180 escaped and
/// spreadsheet formula prefixes are neutralized.
/// </summary>
public static class AuditCsvExport
{
    private static readonly string[] Columns =
    [
        "id", "occurredAt", "actorType", "actorId", "action", "entityType", "entityId",
        "correlationId", "executionId", "reason", "inputHash", "summary"
    ];

    public static async Task<string> BuildAsync(IAuditLog auditLog, AuditEventsExportQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditLog);
        ArgumentNullException.ThrowIfNull(query);

        var builder = new StringBuilder();
        builder.Append(string.Join(',', Columns)).Append("\r\n");
        var pageNumber = 1;
        var written = 0;
        while (true)
        {
            var page = await auditLog.ReadAsync(query.ToFilter(pageNumber), cancellationToken);
            foreach (var item in page.Items)
            {
                AppendRow(builder, item);
                written++;
                if (written >= page.Total) return builder.ToString();
            }
            if (page.Items.Count == 0) break;
            pageNumber++;
        }
        return builder.ToString();
    }

    public static string Escape(string? value)
    {
        value ??= string.Empty;
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        if (value.IndexOfAny([',', '"', '\r', '\n']) >= 0)
            return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        return value;
    }

    private static void AppendRow(StringBuilder builder, AuditEventRecord item)
    {
        var summary = item.Summary.ValueKind == JsonValueKind.Undefined ? "{}" : item.Summary.GetRawText();
        string[] fields =
        [
            item.Id.ToString("D"),
            item.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
            item.ActorType,
            item.ActorId,
            item.Action,
            item.EntityType,
            item.EntityId,
            item.CorrelationId,
            item.ExecutionId?.ToString("D") ?? string.Empty,
            item.Reason ?? string.Empty,
            item.InputHash ?? string.Empty,
            summary
        ];
        builder.Append(string.Join(',', fields.Select(Escape))).Append("\r\n");
    }
}
