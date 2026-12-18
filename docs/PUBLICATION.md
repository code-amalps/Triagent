# Publication kit

Assets and copy for presenting TokenGate publicly. Every number must be copied from a generated
report and reconciled against [CLAIMS.md](CLAIMS.md); never upgrade a mock-only result into a
real-provider or production claim. The P13 (2026-12-17) and P14 (2026-12-18) audits did not run a
browser session, a real provider, Docker verification or CI workflow dispatch: P14 preflight found
`gh`, the Docker daemon, `az`, `ffmpeg` and Playwright unavailable, and the real-provider and
embedding environment variables absent. Screenshot capture, GIF recording and all pending claims
stay listed as human steps below.

**Links to use**

- Repository: <https://github.com/code-amalps/Triagent> (project name TokenGate; the repository
  slug is `Triagent`)
- Release: <https://github.com/code-amalps/Triagent/releases/tag/v1.0.0>
- Docs: <https://code-amalps.github.io/Triagent/>
- CI: <https://github.com/code-amalps/Triagent/actions/workflows/ci.yml>
- Manual Docker/Redis/kind verification workflow: `.github/workflows/verify-docker.yml`
  (checked in on `development`; not yet executed, so no run URL exists)
- Manual Azure what-if workflow (no deploy): `.github/workflows/azure-whatif.yml`
  (checked in on `development`; not yet executed, so no run URL exists)

## Visual assets checklist

| Asset | Path | Status (2026-12-18) | Notes |
|---|---|---|---|
| Dashboard screenshots (light) | `docs/img/dashboard-*.jpg` | Committed earlier | Captured from a local run with the mock provider and development data; product screenshots, not benchmark evidence. Not regenerated in P13 or P14. |
| Dashboard overview (dark) | `docs/img/dashboard-overview-dark.jpg` | Committed earlier | Same tokens/palette as light. |
| Demo GIF | `docs/img/demo.gif` | **Not recorded** | P14 preflight found `ffmpeg` and Playwright absent and the Docker daemon unavailable. Placeholder slot documented in the README; record only from a real local run; do not commit a synthetic animation. |
| Benchmark charts | `docs/benchmark/charts/*.svg` | Generated | Produced by `./scripts/bench.ps1` from the deterministic mock harness. |
| Engram scaffold report | `docs/benchmark/engram-mock.md` | Generated mock/scaffold | Harness validation with the mock provider; **not** an Engram measurement or publication result. |

Repository `docs/img/` contains the 12 committed JPEG screens: login, setup, overview light/dark,
spend, requests, cache-routing, budgets, evaluations, access, audit and settings. They are
product screenshots only; do not attach benchmark numbers to them without the mock qualifier.

### Demo script (45-second recording cut and three-minute live version)

Commands in the first two shells:

```powershell
# Shell 1: API on :8080 (starts Redis Stack when Docker is available)
./scripts/dev-up.ps1
./scripts/seed.ps1

# Optional: generate deterministic mock dashboard data
./scripts/dashboard-seed.ps1

# Shell 2: Angular dashboard dev server on :4200
cd web/tokengate-ui
npm ci
npm start
```

Open `http://localhost:4200` and sign in with the development admin key from
`src/TokenGate.Api/appsettings.json` (`tg_admin_dev_only_change_me`). To drive the API by hand:

```powershell
$body = @{
  model = 'tg-auto'
  messages = @(@{ role = 'user'; content = 'hello' })
} | ConvertTo-Json

$response = Invoke-WebRequest -UseBasicParsing http://localhost:8080/v1/chat/completions `
  -Method Post `
  -Headers @{ Authorization = 'Bearer tg_live_dev_only_change_me'; 'x-tg-tags' = 'extraction' } `
  -ContentType 'application/json' `
  -Body $body
$response.Headers['x-tg-cache']
$response.Headers['x-tg-model-used']
$response.Headers['x-tg-cost-usd']
```

Three-minute path (full narration is in [DEMO.md](DEMO.md)):

| Time | Screen / action | Point to make |
|---|---|---|
| 0:00 | Terminal + OpenAI SDK config | Change only base URL and key; problem is shared provider spend and repeated prompts. |
| 0:20 | Send the request above with `x-tg-tags: extraction` | Point out `x-tg-cache`, `x-tg-model-used` and `x-tg-cost-usd` response headers. |
| 0:45 | Overview (light and dark) | Spend by team/feature/model, request volume, cache hit ratio, estimated savings. |
| 1:15 | Cache and routing (`tg-auto`) | Extraction uses the cheap deployment; reasoning uses premium; fallback chain and circuit breaker. |
| 1:45 | Budgets | 80% soft alert and server-side `429 budget_exceeded` hard stop. |
| 2:10 | Evaluations | Judged pair with cost/quality deltas and bootstrap confidence interval; sample data is synthetic. |
| 2:40 | `docs/benchmark/REPORT.md` + limitations | Six conditions, three seeds, CIs, false-reuse checks; say "deterministic mock harness, simulated provider" and no production claim. |
| 2:55 | Architecture diagram | Close on limits and security docs rather than a headline number. |

For a 45-second GIF, keep the same order and shorten each screen to 5-7 seconds: sign in ->
Overview light/dark -> Cache & routing (`tg-auto`) -> one request with `x-tg-model-used` ->
Budgets -> Evaluations -> benchmark caveat.

### GIF capture checklist

1. Confirm the prerequisites are running: Docker Desktop (optional for Redis Stack), .NET 10,
   Node LTS; start the API, seed and seed dashboard traffic with the commands above.
2. In `web/tokengate-ui`, run `npm start` and open `http://localhost:4200` at a 1440x900 window;
   hide personal browser chrome and notifications; sign in with the development admin key.
3. Record the 45-second path above with OBS/MediaRecorder at 15 fps. While recording, say or
   caption that the provider is simulated and the labels are synthetic.
4. Export at <= 10 MB / 15 fps, check the clip for API keys, tokens, email addresses or personal
   data, and save it as `docs/img/demo.gif`.
5. Replace the README demo placeholder with a Markdown image pointing at the new file
   (README-relative path `docs/img/demo.gif`) and remove the placeholder note. Only commit the GIF
   if it came from a real local run.
6. Re-run `./scripts/ci/check-links.ps1 -Online` and `mkdocs build --strict` after adding the file.

Exact commands if you need to stop/restart the stack: `./scripts/dev-down.ps1` stops the compose
services; `./scripts/dev-up.ps1` starts them again.

### Screenshot refresh checklist (only with a runnable environment)

1. Run `./scripts/dev-up.ps1`, `./scripts/seed.ps1` and `./scripts/dashboard-seed.ps1` in order.
2. Open the dashboard as above and capture the same screens as the screenshot map in
   [DEMO.md](DEMO.md): login, setup, overview light/dark, spend, requests, cache-routing, budgets,
   evaluations, access, audit, settings. Save as `docs/img/dashboard-*.jpg`.
3. Keep the dark overview in sync with the light one, and keep the mock/local data caveat visible.
4. Verify no keys or personal data appear, then run the link checker and docs build.

P13/P14 did not generate new screenshots because no browser/dashboard session was available; the
existing committed JPEGs remain the only screenshots.

## CV bullets (filled only from measured claims)

Every filled bullet below is limited to an evidence-backed claim or is explicitly labelled
mock-only. Placeholders are for human results and must not be replaced with guesses.

| # | CV bullet | CLAIMS rows | Status |
|---|---|---|---|
| 1 | Designed and built an OpenAI-compatible LLM gateway in ASP.NET Core with exact and semantic response caching (tenant-scoped scope hash, numeric guard, fail-open), cost-aware routing with fallback and circuit breaker, server-side budgets, and spend attribution across apps, features and models; verified by automated tests and two sample OpenAI SDK clients. | C01, C02, C03, C06, C08 | Evidence-backed |
| 2 | Built a reproducible six-condition benchmark harness; in its **deterministic mock harness (simulated provider)**, cost per request fell **95.0%** on the W1 support FAQ workload and **68.7%** on W3 mixed enterprise, with **0.00%** semantic false reuse on synthetic labels (see `docs/benchmark/REPORT.md`). | B01, B03, B05 | **Mock-only** — keep the mock/simulated-provider qualifier in the same bullet |
| 3 | Built an evaluation pipeline (LLM-as-judge worker, user feedback, A/B experiments with bootstrap confidence intervals) and tuned semantic reuse on a 240-pair labelled set with the **deterministic mock embedder** (threshold 0.93: 100.00% precision, 34.17% recall, 0.00% false reuse; recall is low). | C09, B06 | C09 evidence-backed (judge logic tested; no real-model judge run); B06 **Mock-only** |
| 4 | Hardened the gateway with hashed keys and role separation, audit log, SSRF allowlist, per-key rate limits, tenant-isolated caching, fail-open cache semantics, and pattern-based PII redaction (100% case-level precision/recall on a 55-case labelled corpus with a 95% regression floor). | C10, C11 | Evidence-backed (corpus-specific; not a guarantee or security audit) |
| 5 | Delivered an Angular operator dashboard, Docker Compose, Helm chart and Azure Bicep deployment assets; published v1.0.0 with multi-arch GHCR images, SBOM/provenance and a GitHub Pages docs site. Bicep and Helm are template-validated; local Docker/kind execution is pending CI verification. | C12, C13, C14, D01, D02 | Evidence-backed for dashboard, release and Pages; templates validated only for Azure/Helm; Docker/kind **not verified** here |
| 6 | Scaffolded an optional Engram joint-benchmark harness (frozen task set validation, E0/E1 request attribution, TokenGate export queries, paired reductions with bootstrap CIs); validated end-to-end against the mock provider only. | C15 | **Mock scaffold only** — not an Engram result; do not quote a reduction |

### Placeholders for human steps (do not fill until the evidence exists)

| Placeholder | What must exist first | CLAIMS row | Human action |
|---|---|---|---|
| `[PENDING: real-model benchmark]` | A capped real run (`./scripts/bench.ps1 -Mode real ... -Confirm`) and a human spot-check agreement file | B10 | Run the gated real benchmark; update `docs/benchmark/real-run.md` and the claims table from the output only. |
| `[PENDING: real embedding sweep]` | A real `semantic-tuning-real.md`/`.csv` from `OpenAICompat` or `AzureOpenAI` | C05, B10 | Run `./scripts/semantic-tune.ps1 -Provider OpenAICompat` (or `AzureOpenAI`) and record the measured precision/recall/false-reuse, including low values. |
| `[PENDING: Docker/Redis/kind CI verification]` | Successful `verify-docker` workflow artifacts (compose smoke, Redis Stack HNSW live test, kind 2-replica smoke) copied into `docs/operations/` | C04, C14 | Trigger `verify-docker` on GitHub Actions (or run its jobs locally) and copy the artifacts/results before claiming any live pass. |
| `[PENDING: Azure what-if / deployment]` | An `azure-whatif` run with repository secrets (no deploy) or an approved human deployment | D01, D03, D04 | Add `AZURE_CREDENTIALS` and `AZURE_SUBSCRIPTION_ID` repository secrets, dispatch `azure-whatif`, and keep template-validated wording until it passes. |
| `[PENDING: real Engram joint benchmark]` | A real agent E0/E1 run through TokenGate with recorded outcomes and request export | C15 | Follow `bench/engram/README.md` with a coding agent and real provider; never use the mock scaffold report as evidence. |
| `[PENDING: demo GIF]` | A recorded clip from a real local dashboard run saved at `docs/img/demo.gif` | n/a (asset) | Follow the GIF capture checklist above. |

**Do not write:** production cost savings, production throughput, real-model quality scores,
"deployed on Azure" (only template-validated/dry-run here), "live Redis Stack/kind/Docker verified"
unless your own CI/local verification record shows a pass, "CI green for the P14 commit" (no `gh`
run check existed), "real embedding sweep completed", "real Engram benchmark shows X%", or any
mock benchmark figure without "deterministic mock harness, simulated provider" in the same
sentence. The P14 spend ledger records `$0.00` real-provider spend and an absent cap; never imply
any real provider spend occurred.

## Shorter version

> Built TokenGate, an OpenAI-compatible LLM gateway (.NET, Redis, Angular) with semantic caching,
> cost-aware routing, budgets and LLM-as-judge evaluation; in a deterministic mock harness
> (simulated provider) cost per request fell up to 95.0% on a synthetic support FAQ workload while
> false reuse and low mock-embedder recall (34.17%) are reported honestly.

## LinkedIn draft (not posted)

> Most GenAI demos stop at a chatbot. I built the part that runs it: TokenGate, an
> OpenAI-compatible LLM gateway (.NET, Redis, Angular).
>
> The problem: several apps share one provider bill, repeated prompts pay full price, and nobody
> can tell whether quality changed when a prompt or model changed.
>
> TokenGate sits in front of the provider with: exact and semantic response caching (tenant-scoped,
> with a numeric guard and fail-open behaviour), cost-aware routing with fallback and retries,
> server-side budgets and spend attribution, and judge-based evaluation with A/B confidence
> intervals.
>
> In a **deterministic mock harness with a simulated provider**, cost per request fell 95.0% on a
> synthetic support FAQ workload and 68.7% on a mixed enterprise workload with 0.00% semantic
> false reuse on synthetic labels. I am explicit that this is not a production bill or a
> real-model quality result; the threshold sweep also showed low recall (34.17%) for the
> deterministic mock embedder, which is why real embedding evaluation is scripted but not yet run.
>
> Code, benchmark report, claims register and limitations:
> https://github.com/code-amalps/Triagent
>
> One lesson: a semantic cache threshold is a precision problem, not a similarity problem. The
> honest number is the false-reuse rate, not the hit rate.

Before posting, re-check every number against [CLAIMS.md](CLAIMS.md) and keep the
mock/simulated-provider qualification in the same sentence as any cost figure.
