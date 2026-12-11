# P8 trimming policy evaluation

Each policy runs independently over a fixed six-scenario corpus. Token counts are the
gateway's deterministic prompt estimate, not provider-reported tokens. "Retention" is a
structural proxy: the system prompt text, the last user message and the tool definitions
survive unchanged. It does not measure answer quality; that comparison belongs to the P9
benchmark harness.

## Results

| Scenario | Policy | Messages before/after | Prompt tokens before/after | Reduction | System kept | Last user kept | Tools kept | Max tokens |
|---|---|---|---|---|---|---|---|---|
| dense-history | history | 31/9 | 423/123 | 70.9% | yes | yes | yes | 0 |
| dense-history | dedupe | 31/31 | 423/423 | 0.0% | yes | yes | yes | 0 |
| dense-history | stabilize | 31/31 | 423/423 | 0.0% | yes | yes | yes | 0 |
| dense-history | max-tokens | 31/31 | 423/423 | 0.0% | yes | yes | yes | 256 |
| dense-history | all | 31/9 | 423/123 | 70.9% | yes | yes | yes | 256 |
| duplicate-context | history | 5/5 | 45/45 | 0.0% | yes | yes | yes | 0 |
| duplicate-context | dedupe | 5/4 | 45/32 | 28.9% | yes | yes | yes | 0 |
| duplicate-context | stabilize | 5/5 | 45/45 | 0.0% | yes | yes | yes | 0 |
| duplicate-context | max-tokens | 5/5 | 45/45 | 0.0% | yes | yes | yes | 256 |
| duplicate-context | all | 5/4 | 45/32 | 28.9% | yes | yes | yes | 256 |
| system-not-first | history | 3/3 | 20/20 | 0.0% | yes | yes | yes | 0 |
| system-not-first | dedupe | 3/3 | 20/20 | 0.0% | yes | yes | yes | 0 |
| system-not-first | stabilize | 3/3 | 20/20 | 0.0% | yes | yes | yes | 0 |
| system-not-first | max-tokens | 3/3 | 20/20 | 0.0% | yes | yes | yes | 256 |
| system-not-first | all | 3/3 | 20/20 | 0.0% | yes | yes | yes | 256 |
| max-tokens-over-cap | history | 2/2 | 15/15 | 0.0% | yes | yes | yes | 4096 |
| max-tokens-over-cap | dedupe | 2/2 | 15/15 | 0.0% | yes | yes | yes | 4096 |
| max-tokens-over-cap | stabilize | 2/2 | 15/15 | 0.0% | yes | yes | yes | 4096 |
| max-tokens-over-cap | max-tokens | 2/2 | 15/15 | 0.0% | yes | yes | yes | 256 |
| max-tokens-over-cap | all | 2/2 | 15/15 | 0.0% | yes | yes | yes | 256 |
| tool-flow | history | 5/5 | 29/29 | 0.0% | yes | yes | yes | 0 |
| tool-flow | dedupe | 5/5 | 29/29 | 0.0% | yes | yes | yes | 0 |
| tool-flow | stabilize | 5/5 | 29/29 | 0.0% | yes | yes | yes | 0 |
| tool-flow | max-tokens | 5/5 | 29/29 | 0.0% | yes | yes | yes | 256 |
| tool-flow | all | 5/5 | 29/29 | 0.0% | yes | yes | yes | 256 |
| short-chat | history | 4/4 | 26/26 | 0.0% | yes | yes | yes | 0 |
| short-chat | dedupe | 4/4 | 26/26 | 0.0% | yes | yes | yes | 0 |
| short-chat | stabilize | 4/4 | 26/26 | 0.0% | yes | yes | yes | 0 |
| short-chat | max-tokens | 4/4 | 26/26 | 0.0% | yes | yes | yes | 1024 |
| short-chat | all | 4/4 | 26/26 | 0.0% | yes | yes | yes | 1024 |

## Per-policy summary

| Policy | Scenarios changed | Messages removed | Prompt tokens removed | Reduction | Structural retention |
|---|---|---|---|---|---|
| history | 1/6 | 22 | 300 | 53.8% | 6/6 |
| dedupe | 1/6 | 1 | 13 | 2.3% | 6/6 |
| stabilize | 1/6 | 0 | 0 | 0.0% | 6/6 |
| max-tokens | 6/6 | 0 | 0 | 0.0% | 6/6 |
| all | 6/6 | 23 | 313 | 56.1% | 6/6 |

## Policy toggles

| Policy | Toggle | Order | Intent |
|---|---|---|---|
| History window | `Trimming:HistoryWindowEnabled` | 3 | Keep the system messages and the newest N non-system messages. |
| Dedupe context | `Trimming:DedupeContextEnabled` | 2 | Remove repeated non-system blocks after whitespace normalization. |
| System stabilization | `Trimming:StabilizeSystemPromptEnabled` | 1 | Move system/developer messages to the front and normalize whitespace. |
| Max-token cap | `Trimming:MaxTokensCapEnabled` | 4 | Apply the route override or default completion cap. |

Dedupe and history are skipped when the request defines tools, because removing turns from a
tool-calling conversation can break tool-call pairing. System stabilization and the cap still
apply.

## Limitations

- Token counts come from the deterministic word estimate, so they are comparable across
  policies but not equal to a provider tokenizer.
- Structural retention is necessary but not sufficient for answer quality. The P9 harness
  measures answer agreement on the evaluation set.
- The corpus is synthetic and deliberately stresses the policies; real traffic may show a
  smaller or larger reduction.

Reproduce:

```powershell
./scripts/semantic-tune.ps1 -Mode trim
```
