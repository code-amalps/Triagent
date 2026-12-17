# Publication kit

Assets and copy for presenting TokenGate publicly. Every number must be copied from a generated
report and reconciled against [CLAIMS.md](CLAIMS.md); never upgrade a mock-only result into a
real-provider or production claim.

**Links to use**

- Repository: <https://github.com/code-amalps/Triagent> (project name TokenGate; the repository
  slug is `Triagent`)
- Release: <https://github.com/code-amalps/Triagent/releases/tag/v1.0.0>
- Docs: <https://code-amalps.github.io/Triagent/>
- CI: <https://github.com/code-amalps/Triagent/actions/workflows/ci.yml>

## Visual assets checklist

| Asset | Path | Status | Notes |
|---|---|---|---|
| Dashboard screenshots (light) | `docs/img/dashboard-*.jpg` | Committed | Local run with mock provider and development data; product screenshots, not benchmark evidence. |
| Dashboard overview (dark) | `docs/img/dashboard-overview-dark.jpg` | Committed | Same tokens/palette as light. |
| Demo GIF | `docs/img/demo.gif` | **Not recorded** | Placeholder slot documented in the README. Record only from a real local run; do not commit a synthetic animation. |
| Benchmark charts | `docs/benchmark/charts/*.svg` | Generated | Produced by `./scripts/bench.ps1` from the mock harness. |

### Recording the GIF

1. Start the stack with `./scripts/dev-up.ps1`, `./scripts/seed.ps1`, then `npm start` in
   `web/tokengate-ui` (`http://localhost:4200`).
2. Use a 1440x900 window, hide personal browser chrome, and sign in with the development admin
   key.
3. Record the 45-second path from [DEMO.md](DEMO.md): sign in -> Overview (light and dark) ->
   Cache & routing (`tg-auto`) -> a request showing `x-tg-model-used` -> Budgets (80% soft alert
   and 429 hard stop) -> Evaluations (A/B interval) -> benchmark caveat.
4. Export at <= 10 MB / 15 fps, verify no keys or personal data appear, save as `docs/img/demo.gif`
   and add it near the top of the README.
5. While recording, say or caption that the provider is simulated and labels are synthetic.

### Screenshot refresh checklist

- Re-run `./scripts/dashboard-seed.ps1` before capturing so metrics come from a known data set.
- Capture the same screen list as [DEMO.md](DEMO.md) ("Screenshot map").
- Keep the dark overview in sync with the light one.
- Do not crop out the caveat that the data is from a local mock run.

## CV bullets (fill only from measured claims)

Project line:

> TokenGate - OpenAI-compatible LLM gateway (ASP.NET Core, Redis, Azure OpenAI, Angular) |
> github.com/code-amalps/Triagent

Pick 3-4 bullets:

- Designed and built an OpenAI-compatible LLM gateway with exact and semantic response caching
  (scope hash + numeric guard), cost-aware model routing with fallback, server-side budgets and
  spend attribution across apps, features and models; verified by automated tests and two sample
  OpenAI SDK clients.
- Built a reproducible six-condition benchmark harness; in its deterministic mock harness
  (simulated provider), W1 support FAQ cost per request fell 95.0% and W3 mixed enterprise fell
  68.7% with 0.00% semantic false reuse on synthetic labels (see `docs/benchmark/REPORT.md`).
- Built an evaluation pipeline (LLM-as-judge worker, user feedback, A/B experiments with
  bootstrap confidence intervals) and tuned semantic reuse on a 240-pair labelled set with the
  mock embedder (100.00% precision, 34.17% recall, 0.00% false reuse at threshold 0.93).
- Hardened the gateway with hashed keys and role separation, SSRF allowlist, tenant-isolated
  caching, pattern-based PII redaction (100% case-level precision/recall on a 55-case corpus with
  a 95% regression floor), fail-open cache semantics, and CI covering build, tests, image scans,
  Bicep and docs link checks.
- Delivered an Angular operator dashboard and deployment assets (Docker Compose, Helm chart,
  Azure Bicep template validated in dry-run) and published v1.0.0 with multi-arch GHCR images,
  SBOM/provenance and a GitHub Pages docs site.

**Do not write:** production cost savings, production throughput, real-model quality scores,
"deployed on Azure" (only template-validated/dry-run here), or "live Redis Stack/kind verified"
unless your own verification record shows it passed.

## Shorter version

> Built TokenGate, an LLM gateway (.NET, Redis, Angular) with semantic caching, cost-aware
> routing, budgets and LLM-as-judge evaluation; reduced mock-workload cost per request by up to
> 95.0% in a deterministic simulated-provider benchmark while reporting false-reuse and recall
> honestly.

## LinkedIn draft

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
> In a deterministic mock harness with a simulated provider, cost per request fell 95.0% on a
> synthetic support FAQ workload and 68.7% on a mixed enterprise workload with 0.00% semantic
> false reuse on synthetic labels. I am explicit that this is not a production bill or a
> real-model quality result; the threshold sweep also showed low recall (34.17%) for the
> deterministic embedder, which is why real embedding evaluation is scripted but not yet run.
>
> Code, benchmark report, claims register and limitations:
> https://github.com/code-amalps/Triagent
>
> One lesson: a semantic cache threshold is a precision problem, not a similarity problem. The
> honest number is the false-reuse rate, not the hit rate.

Before posting, re-check every number against [CLAIMS.md](CLAIMS.md) and keep the mock/simulated
provider qualification in the same sentence as any cost figure.
