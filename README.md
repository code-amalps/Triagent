# TokenGate

TokenGate is an OpenAI-compatible LLM gateway. Point an existing OpenAI SDK at it by changing
only the base URL and key, and get response caching, cost-aware model routing, token and cost
attribution, budgets, prompt logging with redaction, and LLM-as-judge quality evaluation.

> **Status:** active build. P0-P4 (foundations through routing, fallback and resilience) are complete.

## Why

Teams with several GenAI features face unattributed spend, repeated expensive calls, and no
way to tell whether quality changed after a prompt or model change. TokenGate sits in front of
the provider and makes those trade-offs visible and controllable.

## Quickstart

Prerequisites: .NET SDK 10, Node.js LTS (dashboard), Docker Desktop (optional, for Redis).

```powershell
git clone https://github.com/code-amalps/TokenGate.git
cd TokenGate
./scripts/dev-up.ps1
```

Without Docker the API still runs with the in-memory cache and SQLite:

```powershell
dotnet run --project src/TokenGate.Api --urls http://localhost:8080
curl http://localhost:8080/healthz
```

## Repository layout

| Path | Purpose |
|---|---|
| `src/TokenGate.Api` | Minimal API host, endpoints, middleware |
| `src/TokenGate.Core` | Domain models, pipeline abstractions, pricing, budgets |
| `src/TokenGate.Providers` | Mock, OpenAI-compatible and Azure OpenAI adapters |
| `src/TokenGate.Cache` | Exact and semantic cache implementations |
| `src/TokenGate.Persistence` | EF Core DbContext, migrations, repositories |
| `src/TokenGate.Workers` | Async writer, eval worker, rollup, alerts |
| `src/TokenGate.Evaluation` | Judge prompts, scoring, comparison statistics |
| `src/TokenGate.Benchmark` | Workload generator and benchmark runner |
| `web/tokengate-ui` | Angular dashboard |
| `docs/plan` | The full build plan and specifications |

## Development

```powershell
dotnet build TokenGate.sln
dotnet test TokenGate.sln
```

Configuration lives in `src/TokenGate.Api/appsettings.json`; secrets belong in environment
variables or a local, git-ignored file. See `docs/DECISIONS.md` for the running decision log.

## License

MIT. See [LICENSE](LICENSE).
