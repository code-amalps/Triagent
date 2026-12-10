# Payload redaction

TokenGate stores a **redacted copy** of prompts and responses for debugging and evaluation.
Raw payloads are never written to logs, and redacted payloads are deleted by a retention job
(default 30 days).

## What is captured

Capture happens only when **all** of these are true:

- `PayloadLogging:Enabled` is true;
- the calling key has `AllowLogging` enabled;
- the request is selected by `PayloadLogging:SampleRate` (default `1.0` in development);
- the model call succeeds, or a cache entry is served.

Payload writes are telemetry: a full queue or a database error drops rows instead of slowing
the request path. Retention is enforced by `PayloadRetentionService`, which deletes rows whose
`ExpiresAt` has passed.

## Detectors

`RegexRedactor` applies these built-in detectors, in order, and replaces each match with
`[REDACTED:<CATEGORY>]`:

| Category | Detection | Validation |
|---|---|---|
| `API_KEY` | `tg_` gateway keys, `sk-`, `AKIA`, `ghp_`, `xox[baprs]-`, `AIza` | shape only |
| `JWT` | three base64url segments starting with `eyJ` | shape only |
| `EMAIL` | standard address shape | none |
| `CARD` | 13–19 digit candidates with optional spaces/dashes | Luhn checksum |
| `IBAN` | country code + 2 digits + 11–30 alphanumeric chars | ISO 13616 mod-97 |
| `PHONE` | E.164 (`+…`) and North-American `3-3-4` shapes | none |
| custom | `Redaction:CustomPatterns` | regex |

Luhn and mod-97 validation are the main protection against false positives: dates, order ids,
version strings, UUIDs, invoice numbers and other long numeric identifiers survive.

## Measured precision and recall

The test corpus in
`tests/TokenGate.Evaluation.Tests/RedactionCorpusTests.cs` contains 55 labelled cases: 30
false-positive traps and 25 sensitive cases (emails, phones, cards, keys, JWTs and IBANs, plus
mixed cases). Each case is scored independently:

- **Recall** — every labelled sensitive value disappeared and the expected number of
  replacements occurred.
- **Precision** — every deliberate trap survived and no extra replacement occurred.

Current result on this corpus: **100% case-level recall and 100% case-level precision**. The
suite asserts a floor of 95% for both metrics, so a regression fails the build.

These numbers describe the corpus, not a guarantee for arbitrary production text. Redaction is
best effort.

## Known gaps

- Free-form names, postal addresses, dates of birth and account numbers without a checksum are
  not detected.
- Tokens that do not match one of the known prefixes are treated as ordinary text.
- Redaction markers are not reversible; treat stored payloads as a debugging aid, not a system
  of record.
- The sampler is per process and uses shared randomness, so exact percentages vary slightly at
  low volume.
- Regex can be defeated by deliberate obfuscation (spacing, homoglyphs, splitting a secret
  across messages). Do not send secrets to the gateway.

## Configuration

```json
{
  "PayloadLogging": {
    "Enabled": true,
    "SampleRate": 1.0,
    "RetentionDays": 30,
    "MaxPromptChars": 20000,
    "MaxResponseChars": 20000
  },
  "Redaction": {
    "CustomPatterns": [
      { "Name": "employee id", "Pattern": "EMP-\\d{6}" }
    ]
  }
}
```
