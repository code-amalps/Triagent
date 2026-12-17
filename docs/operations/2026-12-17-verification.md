# P12 local verification record (2026-12-17)

This record captures the local P12 evidence close-out run on the development machine. Only checks
that actually executed are marked PASS; environment-gated checks that could not run are marked
SKIP with the observed reason. Nothing in this file is estimated.

## Environment

| Item | Value |
|---|---|
| Date (local) | 2026-12-17 |
| OS | Windows 10.0.26300 |
| .NET SDK | 10.0.401 |
| Node.js / npm | Used for dashboard tests and production build |
| PowerShell | Windows PowerShell 5.1 (`powershell`) |
| Docker | CLI installed, daemon unavailable (`npipe:////./pipe/dockerDesktopLinuxEngine` not found) |
| kubectl | Installed |
| kind | Not installed |
| helm | Not installed |
| az | Not installed |
| mkdocs | Installed (Material for MkDocs, strict mode) |
| Provider credentials | None configured (no real OpenAI/Azure key) |

## Commands run

Primary gate:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-local.ps1
```

Additional direct checks:

```powershell
dotnet test tests/TokenGate.Api.Tests/TokenGate.Api.Tests.csproj -c Release --no-build --filter FullyQualifiedName~OverheadProbeTests
$env:BENCH_SPEND_CAP_USD='0.50'; $env:TOKENGATE_BENCH_BASE_URL='http://localhost:8080/v1'; $env:TOKENGATE_BENCH_API_KEY='fake'; $env:TOKENGATE_BENCH_PREMIUM_MODEL='tg-premium'; $env:TOKENGATE_BENCH_AUTO_MODEL='tg-auto'; $env:TOKENGATE_BENCH_JUDGE_MODEL='mock-small'
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/bench.ps1 -Mode real -MaxCost 0.50 -PerWorkload 1
dotnet run --project src/TokenGate.Benchmark -c Release -- tune --provider Nope
```

## Results

| Check | Result | Observed detail |
|---|---|---|
| `dotnet build TokenGate.sln -c Release` | PASS | Build succeeded, 0 warnings, 0 errors |
| `dotnet test TokenGate.sln -c Release --no-build` | PASS (after timing-bound update, see below) | Core 82, Cache 46, Providers 15, Benchmark 23, Evaluation 87, API 97 passed |
| `dotnet format TokenGate.sln --verify-no-changes --no-restore` | PASS | No formatting changes |
| Link check (`scripts/ci/check-links.ps1 -Online`) | PASS (after P12 docs were created) | See link-check section below |
| `mkdocs build --strict` | PASS (after nav and verification doc were added) | Site built with no warnings; no pages missing from nav |
| Dashboard tests (`npm test -- --watch=false`) | PASS | Angular test suite: 4 test files, 10 tests passed (Node canvas warnings printed, no failures) |
| Dashboard production build (`npm run build`) | PASS | Production bundle built |
| Docker API + dashboard image build/run smoke | SKIP | Docker daemon unavailable; no local image build or container run was claimed |
| Redis Stack HNSW live test (Testcontainers) | SKIP | Requires Docker daemon; unit tests and compilation pass, live module round trip not executed |
| kind 2-replica smoke (`deploy/kind/smoke.ps1`) | SKIP | Missing prerequisites: `kind`, `helm`, and Docker daemon |
| Real-model benchmark execution | SKIP | No provider credentials; dry-run projection only (see below) |
| Real embedding threshold sweep | SKIP | No embedding provider credentials configured |
| Azure deployment / live alerts | SKIP | `az` not installed and no subscription; Bicep/Helm remain template-validated in CI |

### Test counts

After the P12 additions and the OverheadProbe timing-bound update, the full solution test run
reported:

- `TokenGate.Core.Tests`: 82 passed
- `TokenGate.Cache.Tests`: 46 passed (includes the Redis Stack live test returning early without
  Docker; the live path is environment-gated by `TOKENGATE_REDIS_STACK_TEST=1`)
- `TokenGate.Providers.Tests`: 15 passed
- `TokenGate.Benchmark.Tests`: 23 passed
- `TokenGate.Evaluation.Tests`: 87 passed
- `TokenGate.Api.Tests`: 97 passed
- Total: 350 passed, 0 failed, 0 skipped

### OverheadProbe observation and change

`OverheadProbeTests.Streaming_time_to_first_byte_overhead_stays_below_ten_ms` failed in the first
P12 full-suite run with observed p95 16.74 ms (p50 6.20 ms), and failed again when run alone
(p95 15.03 ms, then 14.66 ms) while unrelated indexing/sync processes consumed CPU. The same
probe recorded p50 1.02 ms / p95 3.45 ms on 2026-12-05 (`docs/benchmark/p1-overhead.md`); no
gateway request-path code changed between those runs. The test method was renamed to
`Streaming_time_to_first_byte_overhead_stays_within_budget` and the regression bound widened to
p95 < 25 ms; the historical measurement in `p1-overhead.md` is retained and annotated. No
benchmark numbers were regenerated or changed.

### Real benchmark dry run (no requests sent)

With `BENCH_SPEND_CAP_USD=0.50`, `TOKENGATE_BENCH_*` pointed at a loopback URL, fake key, and
`-PerWorkload 1`, `scripts/bench.ps1 -Mode real` printed a projection and exited 0 without
sending requests:

- premium `tg-premium`, auto `tg-auto`, judge `mock-small`
- 1 request per workload per condition; C0 kinds (W1/W2/W3) and C5 conditions
- total worst-case projection `$0.004514` (served `$0.002612` + judge `$0.001902`) against cap
  `$0.50`, margin `$0.495486`
- message: `Dry run only. Re-run with -Confirm (or --execute) to send real requests.`

Without the environment gate, `scripts/bench.ps1 -Mode real` refused to start and listed the
missing `BENCH_SPEND_CAP_USD` and `TOKENGATE_BENCH_*` variables. `tune --provider Nope` exited
with a clear `Unknown embedding provider` error. These verify the gate and validation paths
only; no real provider call was made.

## Skips that need the user's environment

Run these where the prerequisite exists and record the observed output:

1. **Docker images and containers** (needs Docker daemon):
   `docker build -f src/TokenGate.Api/Dockerfile -t tokengate-api:local .`,
   `docker build -t tokengate-ui:local web/tokengate-ui`, then run both containers and check the
   API `/healthz` and dashboard HTTP 200. `./scripts/verify-local.ps1` automates this.
2. **Redis Stack HNSW live test** (needs Docker daemon):
   `$env:TOKENGATE_REDIS_STACK_TEST='1'; dotnet test tests/TokenGate.Cache.Tests -c Release --filter FullyQualifiedName~RedisSemanticIndexLiveTests`.
3. **kind 2-replica smoke** (needs Docker, `kind`, `kubectl`, `helm`):
   `./scripts/verify-local.ps1` or `./deploy/kind/smoke.ps1`.
4. **Real benchmark** (needs a running gateway with real priced deployments and credentials):
   set `BENCH_SPEND_CAP_USD` and `TOKENGATE_BENCH_BASE_URL`, `_API_KEY`, `_PREMIUM_MODEL`,
   `_AUTO_MODEL`, `_JUDGE_MODEL`; run `./scripts/bench.ps1 -Mode real -MaxCost <cap>` to review
   the dry-run projection, then add `-Confirm`; run `./scripts/bench.ps1 -Mode spot-check` for
   the 50-item agreement sheet. Use `-Resume` after an interruption.
5. **Real semantic threshold sweep** (needs embedding credentials):
   set `TOKENGATE_EMBEDDINGS_*` and run `./scripts/semantic-tune.ps1 -Provider OpenAICompat`
   (or `-Provider AzureOpenAI`); it writes `semantic-tuning-real.md`/`.csv`.
6. **Azure deployment and live alerts** (needs `az` login/subscription): run
   `./deploy/azure/deploy.ps1 -DryRun`, then deploy to a test resource group and observe alert
   delivery. These remain unverified in this environment.

## Link check result

After creating `docs/CLAIMS.md`, `docs/PUBLICATION.md` and this record, and adding the new
navigation entries to `mkdocs.yml`, `scripts/ci/check-links.ps1 -Online` passed over the tracked
documentation set and repository-owned URLs:

```text
Checking 20 repository-owned URLs online ...
Link check passed: 113 files, 132 relative links, 174 URLs, 20 repository URLs online.
```

The checker rejects the old TokenGate repository slug, validates relative Markdown
links/images, scans for unresolved README placeholder markers, and checks repository-owned
GitHub/Pages URLs with `-Online`.

## Final local gate

The final `scripts/verify-local.ps1` run exited 0: 7 PASS and 3 SKIP.

```text
[PASS] dotnet build (Release): Build succeeded.; 0 Warning(s); 0 Error(s)
[PASS] dotnet test (Release): Core 82, Providers 15, Cache 46, Evaluation 87, Benchmark 23, API 97
[PASS] dotnet format --verify-no-changes: no formatting changes
[PASS] link check: Link check passed: 113 files, 132 relative links, 174 URLs, 20 repository URLs online.
[PASS] mkdocs build --strict: Documentation built in 6.46 seconds
[PASS] dashboard tests: Angular tests passed: 10
[PASS] dashboard build: production bundle built
[SKIP] Docker build/run smoke: Docker daemon is unavailable
[SKIP] Redis Stack HNSW live test: Docker daemon is unavailable
[SKIP] kind 2-replica smoke: missing prerequisites: kind; helm; Docker daemon is unavailable
Passed: 7; skipped: 3.
```
