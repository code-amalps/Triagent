using FluentAssertions;
using TokenGate.Evaluation.Redaction;

namespace TokenGate.Evaluation.Tests;

/// <summary>
/// Case-level corpus for the redactor. Every case is scored twice:
/// recall = the sensitive value disappeared (and the expected count was reached),
/// precision = every deliberate false-positive trap survived and nothing extra was redacted.
/// The thresholds asserted here are the documented bar; see docs/REDACTION.md.
/// </summary>
public sealed class RedactionCorpusTests
{
    private sealed record Case(
        string Name,
        string Input,
        string[] Sensitive,
        string[] Preserved,
        int ExpectedCount);

    private static readonly RegexRedactor Redactor = new();

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (var item in Corpus)
        {
            data.Add(item.Name);
        }

        return data;
    }

    private static readonly Case[] Corpus =
    [
        // ---------- false-positive traps: these must not be redacted ----------
        new("iso-date", "The report is dated 2026-12-09.", [], ["2026-12-09"], 0),
        new("slash-date", "Due on 12/09/2026 at noon.", [], ["12/09/2026"], 0),
        new("order-id", "Order ORDER-4821 shipped.", [], ["ORDER-4821"], 0),
        new("plain-id", "Invoice 4821 is paid.", [], ["4821"], 0),
        new("semver", "Release v1.2.3 is live.", [], ["v1.2.3"], 0),
        new("uuid", "id=3e4fe88a-1b2c-4d5e-8f90-123456789abc", [],
            ["3e4fe88a-1b2c-4d5e-8f90-123456789abc"], 0),
        new("invalid-card", "Card 4111 1111 1111 1112 was declined.", [], ["4111 1111 1111 1112"], 0),
        new("non-luhn-digits", "Reference 1234 5678 9012 3456.", [], ["1234 5678 9012 3456"], 0),
        new("ten-digit-number", "Call extension 0123456789.", [], ["0123456789"], 0),
        new("invalid-iban", "IBAN XX00ABCD1234567890 is fake.", [], ["XX00ABCD1234567890"], 0),
        new("bare-handle", "Follow @openai for updates.", [], ["@openai"], 0),
        new("local-address", "user@localhost is not routable.", [], ["user@localhost"], 0),
        new("time", "Scheduled for 12:30:45 UTC.", [], ["12:30:45"], 0),
        new("ipv4", "Host 192.168.1.1 responded.", [], ["192.168.1.1"], 0),
        new("port", "Listening on port 8080.", [], ["8080"], 0),
        new("hex-colour", "Color #A1B2C3 applied.", [], ["#A1B2C3"], 0),
        new("short-sk", "SKU sk-1 is internal.", [], ["sk-1"], 0),
        new("product-name", "TokenGate tg-auto route.", [], ["tg-auto"], 0),
        new("short-key", "tg_live_short", [], ["tg_live_short"], 0),
        new("currency", "Total is 1,234.56 USD.", [], ["1,234.56"], 0),
        new("vanity-phone", "Dial 1-800-FLOWERS.", [], ["1-800-FLOWERS"], 0),
        new("commit", "Commit 3e4fe88 fixed it.", [], ["3e4fe88"], 0),
        new("windows-path", @"C:\Users\Amal\Projects", [], [@"C:\Users\Amal\Projects"], 0),
        new("ipv6", "Address ::1 loopback.", [], ["::1"], 0),
        new("scientific", "Value 1.234e-10.", [], ["1.234e-10"], 0),
        new("semver-range", ">=2.0.0 <3.0.0", [], [">=2.0.0 <3.0.0"], 0),
        new("coordinates", "lat 47.6062, lon -122.3321", [], ["47.6062", "-122.3321"], 0),
        new("jwt-shaped-short", "eyJhbGci.short.token", [], ["eyJhbGci.short.token"], 0),
        new("task-manager", "task-manager is a word", [], ["task-manager"], 0),
        new("iso-datetime", "2026-12-09T03:51:51Z", [], ["2026-12-09T03:51:51Z"], 0),

        // ---------- sensitive values: these must be redacted ----------
        new("email", "Contact alice@example.com today.", ["alice@example.com"], ["Contact", "today."], 1),
        new("two-emails", "a@b.co and c@d.org", ["a@b.co", "c@d.org"], ["and"], 2),
        new("e164-phone", "Call +14155550123 now.", ["+14155550123"], ["Call", "now."], 1),
        new("na-phone-parens", "Reach me at (415) 555-0123.", ["(415) 555-0123"], ["Reach me at"], 1),
        new("na-phone-dashes", "Reach me at 415-555-0123.", ["415-555-0123"], ["Reach me at"], 1),
        new("na-phone-country", "Call 1-415-555-0123.", ["1-415-555-0123"], ["Call"], 1),
        new("visa-spaced", "Pay with 4111 1111 1111 1111.", ["4111 1111 1111 1111"], ["Pay with"], 1),
        new("visa-compact", "Pay with 4111111111111111.", ["4111111111111111"], ["Pay with"], 1),
        new("mastercard-dashed", "Pay with 5555-5555-5555-4444.", ["5555-5555-5555-4444"], ["Pay with"], 1),
        new("card-in-sentence", "The card 4111 1111 1111 1111 expires soon.",
            ["4111 1111 1111 1111"], ["The card", "expires soon."], 1),
        new("tg-key", "key tg_live_abcdefghijklmnop", ["tg_live_abcdefghijklmnop"], ["key"], 1),
        new("openai-key", "sk-abcdefghijklmnopqrstuvwxyz", ["sk-abcdefghijklmnopqrstuvwxyz"], [], 1),
        new("aws-key", "AKIAIOSFODNN7EXAMPLE", ["AKIAIOSFODNN7EXAMPLE"], [], 1),
        new("github-key", "ghp_abcdefghijklmnopqrstuvwxyz0123456789",
            ["ghp_abcdefghijklmnopqrstuvwxyz0123456789"], [], 1),
        new("slack-key", "xoxb-1234567890-abcdefghij", ["xoxb-1234567890-abcdefghij"], [], 1),
        new("google-key", "AIzaSyD-1234567890abcdefghijklmnopqrstuv",
            ["AIzaSyD-1234567890abcdefghijklmnopqrstuv"], [], 1),
        new("jwt", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U",
            ["eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U"], [], 1),
        new("iban-gb", "GB82WEST12345698765432", ["GB82WEST12345698765432"], [], 1),
        new("iban-de", "DE89370400440532013000", ["DE89370400440532013000"], [], 1),
        new("iban-lower", "gb82west12345698765432", ["gb82west12345698765432"], [], 1),
        new("email-phone", "alice@example.com +14155550123",
            ["alice@example.com", "+14155550123"], [], 2),
        new("email-card", "Customer alice@example.com paid with 4111 1111 1111 1111.",
            ["alice@example.com", "4111 1111 1111 1111"], ["Customer", "paid with"], 2),
        new("key-email", "key tg_live_abcdefghijklmnop for alice@example.com",
            ["tg_live_abcdefghijklmnop", "alice@example.com"], ["for"], 2),
        new("jwt-iban", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U GB82WEST12345698765432",
            ["eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U", "GB82WEST12345698765432"], [], 2),
        new("uppercase-email", "ALICE@EXAMPLE.COM", ["ALICE@EXAMPLE.COM"], [], 1)
    ];

    [Theory]
    [MemberData(nameof(Names))]
    public void Case_redacts_sensitive_values_without_over_redacting(string name)
    {
        var item = Corpus.Single(entry => entry.Name == name);
        var result = Redactor.Redact(item.Input);

        foreach (var sensitive in item.Sensitive)
        {
            result.Text.Should().NotContain(sensitive, $"{item.Name} must redact its secret");
        }

        foreach (var preserved in item.Preserved)
        {
            result.Text.Should().Contain(preserved, $"{item.Name} must not redact ordinary text");
        }

        result.Count.Should().Be(item.ExpectedCount, $"{item.Name} redaction count");
    }

    [Fact]
    public void Corpus_meets_documented_precision_and_recall()
    {
        var recalls = new List<bool>();
        var precisions = new List<bool>();

        foreach (var item in Corpus)
        {
            var result = Redactor.Redact(item.Input);
            recalls.Add(item.Sensitive.All(value => !result.Text.Contains(value)) &&
                        result.Count >= item.Sensitive.Length);
            precisions.Add(item.Preserved.All(value => result.Text.Contains(value)) &&
                           result.Count == item.ExpectedCount);
        }

        var recall = (double)recalls.Count(passed => passed) / recalls.Count;
        var precision = (double)precisions.Count(passed => passed) / precisions.Count;

        Corpus.Should().HaveCountGreaterThanOrEqualTo(50);
        recall.Should().BeGreaterThanOrEqualTo(0.95,
            $"case-level recall was {recall:P1}; see docs/REDACTION.md");
        precision.Should().BeGreaterThanOrEqualTo(0.95,
            $"case-level precision was {precision:P1}; see docs/REDACTION.md");
    }

    [Fact]
    public void Custom_patterns_apply_after_built_in_detectors()
    {
        var redactor = new RegexRedactor(
        [
            new CustomRedactionPattern { Name = "employee id", Pattern = @"EMP-\d{6}" }
        ]);

        var result = redactor.Redact("Employee EMP-123456 emailed alice@example.com");

        result.Text.Should().Contain("[REDACTED:EMPLOYEE_ID]");
        result.Text.Should().Contain("[REDACTED:EMAIL]");
        result.Count.Should().Be(2);
        result.Categories.Should().ContainKey("EMPLOYEE_ID").WhoseValue.Should().Be(1);
    }

    [Fact]
    public void Empty_input_is_returned_unchanged()
    {
        Redactor.Redact(null).Text.Should().BeEmpty();
        Redactor.Redact(string.Empty).Count.Should().Be(0);
    }
}
