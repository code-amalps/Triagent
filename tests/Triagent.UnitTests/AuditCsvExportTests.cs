using System.Text.Json;
using Shouldly;
using Triagent.Api.Auditing;
using Triagent.Application.Auditing;
using Xunit;

namespace Triagent.UnitTests;

public sealed class AuditCsvExportTests
{
    [Fact]
    public async Task Export_pages_through_all_matching_records_and_applies_the_same_filters()
    {
        var records = Enumerable.Range(0, 150).Select(index => Record(index)).ToArray();
        var auditLog = new PagedAuditLog(records);

        var csv = await AuditCsvExport.BuildAsync(auditLog, new AuditEventsExportQuery(
            CorrelationId: "corr-1", EntityType: "ticket", EntityId: "ticket-1", ActorType: "User"));

        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(151);
        lines[0].ShouldBe("id,occurredAt,actorType,actorId,action,entityType,entityId,correlationId,executionId,reason,inputHash,summary");
        auditLog.Filters.Count.ShouldBe(2);
        auditLog.Filters.Select(filter => filter.Page).ShouldBe([1, 2]);
        auditLog.Filters.ShouldAllBe(filter => filter.PageSize == AuditEventsExportQuery.ExportPageSize &&
            filter.CorrelationId == "corr-1" && filter.EntityType == "ticket" && filter.EntityId == "ticket-1" &&
            filter.ActorType == AuditActorType.User);
        lines.Count(line => line.Contains("corr-1", StringComparison.Ordinal)).ShouldBe(150);
    }

    [Fact]
    public void Csv_escape_quotes_commas_newlines_and_neutralizes_formula_prefixes()
    {
        AuditCsvExport.Escape("plain").ShouldBe("plain");
        AuditCsvExport.Escape("a,b").ShouldBe("\"a,b\"");
        AuditCsvExport.Escape("a\"b").ShouldBe("\"a\"\"b\"");
        AuditCsvExport.Escape("line1\nline2").ShouldBe("\"line1\nline2\"");
        AuditCsvExport.Escape("=SUM(A1)").ShouldBe("'=SUM(A1)");
        AuditCsvExport.Escape("+1").ShouldBe("'+1");
        AuditCsvExport.Escape("-1").ShouldBe("'-1");
        AuditCsvExport.Escape("@cmd").ShouldBe("'@cmd");
        AuditCsvExport.Escape(null).ShouldBe("");
    }

    [Fact]
    public async Task Export_rows_contain_all_contract_columns_and_validator_rejects_bad_input()
    {
        var id = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var executionId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var occurredAt = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        var record = new AuditEventRecord(id, occurredAt, "User", "user-1", "ticket.created", "ticket", "ticket-1",
            "corr,1", executionId, "reason \"quoted\"", "hash-1", JsonDocument.Parse("""{"changed":true}""").RootElement.Clone());
        var auditLog = new PagedAuditLog([record]);

        var csv = await AuditCsvExport.BuildAsync(auditLog, new AuditEventsExportQuery());

        csv.ShouldContain(id.ToString("D"));
        csv.ShouldContain(occurredAt.ToString("O"));
        csv.ShouldContain("\"corr,1\"");
        csv.ShouldContain("\"reason \"\"quoted\"\"\"");
        csv.ShouldContain("\"{\"\"changed\"\":true}\"");

        var validator = new AuditEventsExportQueryValidator();
        (await validator.ValidateAsync(new AuditEventsExportQuery())).IsValid.ShouldBeTrue();
        (await validator.ValidateAsync(new AuditEventsExportQuery(Format: "CSV"))).IsValid.ShouldBeTrue();
        (await validator.ValidateAsync(new AuditEventsExportQuery(Format: "json"))).IsValid.ShouldBeFalse();
        (await validator.ValidateAsync(new AuditEventsExportQuery(ActorType: "Robot"))).IsValid.ShouldBeFalse();
        (await validator.ValidateAsync(new AuditEventsExportQuery(From: occurredAt, To: occurredAt.AddMinutes(-1)))).IsValid.ShouldBeFalse();
        (await validator.ValidateAsync(new AuditEventsExportQuery(CorrelationId: new string('c', 129)))).IsValid.ShouldBeFalse();
    }

    private static AuditEventRecord Record(int index) => new(
        Guid.Parse($"00000000-0000-4000-8000-{index:D12}"),
        new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero).AddSeconds(-index),
        "User", "user-1", "ticket.created", "ticket", "ticket-1", "corr-1", null, null, null,
        JsonDocument.Parse("{}").RootElement.Clone());

    private sealed class PagedAuditLog(IReadOnlyList<AuditEventRecord> records) : IAuditLog
    {
        public List<AuditEventFilter> Filters { get; } = [];

        public void Write(AuditWriteRequest entry) => throw new NotSupportedException();

        public Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default)
        {
            Filters.Add(filter);
            var items = records.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToArray();
            return Task.FromResult(new AuditEventPage(items, records.Count, filter.Page, filter.PageSize));
        }
    }
}
