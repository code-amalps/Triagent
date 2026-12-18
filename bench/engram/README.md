# Engram joint benchmark (P11 scaffold)

Optional protocol for measuring EnGram's effect on billed tokens using TokenGate's request log.
Engram stays standalone and offline; TokenGate only observes. The harness is scaffolded and tested
against the TokenGate **mock provider** only. No real Engram or real-agent run is committed.

## Files

| Path | Purpose |
|---|---|
| `bench/engram/tasks/tasks.example.json` | Example 12-task set on a frozen commit. Replace with your own 10-20 tasks on one frozen repo commit. |
| `scripts/engram-bench.ps1` | Protocol runner: `validate`, `prepare`, `collect`, `report`. |
| `scripts/ci/engram-mock-smoke.ps1` | Local end-to-end scaffold test with the mock provider. |
| `src/TokenGate.Benchmark/EngramBenchmark.cs` | Task validation, request attribution, paired statistics, bootstrap CIs and report generator. |
| `docs/benchmark/engram-mock.md` | Generated mock/scaffold report; not an Engram measurement. |

## Task set format

`tasks.example.json` contains `version: 1`, one `repo`, one frozen `commit`, and 10-20 `tasks`:

- `id`: unique short id (`t01`).
- `title`: short description.
- `category`: one of `bug-fix`, `feature`, `refactor`, `explain-code`.
- `prompt`: the exact prompt sent to the agent for both conditions.
- `successCriteria`: checklist or test command decided **before** running.

## Protocol

1. Start TokenGate with a real provider deployment and pricing configured. Make sure the tenant is
   isolated for this benchmark.
2. Prepare the tenant (`name: engram-bench`) and two gateway keys whose default apps are
   `engram-E0` and `engram-E1` (condition attribution). The script prints key prefixes only and
   writes the raw keys to the gitignored `artifacts/engram/credentials.json`.
3. Configure the coding-agent client to point at TokenGate. For every agent run, set
   `x-tg-tags: engram,task=<taskId>,attempt=<attempt>` on the client's TokenGate requests (the
   attempt tag defaults to `1` if omitted), and use the `E0` key when Engram is not enabled and
   the `E1` key when the Engram MCP server is enabled. Use the same model, settings and clean
   checkout per run; randomize E0/E1 order.
4. Record each run outcome in a CSV with columns
   `taskId,condition,attempt,success,wallTimeSeconds,notes` (`condition` is `E0` or `E1`;
   `success` is `true`/`false`). Optionally repeat each pair 3 times (`attempt` 1-3).
5. Collect TokenGate's request export for the benchmark tenant and generate the report:

```powershell
$env:TOKENGATE_ADMIN_KEY = '<admin gateway key>'
./scripts/engram-bench.ps1 -Mode validate -Tasks bench/engram/tasks/tasks.example.json
./scripts/engram-bench.ps1 -Mode prepare
./scripts/engram-bench.ps1 -Mode collect -OutDirectory artifacts/engram/run
./scripts/engram-bench.ps1 -Mode report `
  -OutDirectory artifacts/engram/run `
  -Outcomes artifacts/engram/run/outcomes.csv `
  -OutputDirectory docs/benchmark/engram-real `
  -Label '<agent> + <model>'
```

`collect` calls `GET /admin/v1/export/requests?format=csv` filtered to the benchmark tenant,
then `report` attributes rows by app (`engram-E0`/`engram-E1`) and tags
(`task=<id>`, `attempt=<n>`), joins them to outcomes, and writes `report.md`, `summary.json`,
`per-task.csv`, `requests-by-condition.csv` and `pairs.csv`. Billed prompt tokens, completion
tokens, cached prompt tokens and cost come from TokenGate's metered request rows.

## Mock scaffold test

```powershell
./scripts/ci/engram-mock-smoke.ps1
```

This starts a temporary local TokenGate API with the mock provider, creates the benchmark tenant
and keys, sends one E0/E1 request per example task (E1 prompts are shortened only to exercise the
report pipeline), collects the export and writes `docs/benchmark/engram-mock/` and
`docs/benchmark/engram-mock.md`. The report is explicitly marked mock/scaffold and must never be
used as evidence of Engram's effect.

## Claim wording

Only after a real recorded run:

> On N coding tasks in repo R using agent A and model M, enabling Engram changed billed input
> tokens by X% (95% CI a-b) with task success S1 vs S2.

Report per-task and aggregate results with the measured CI (wide intervals included), and keep
the task-success comparison in the same sentence. Agents already use partial reads and grep, so
record the baseline honestly.
