# TokenGate documentation

TokenGate is an OpenAI-compatible LLM gateway. Point an existing OpenAI SDK at it by changing
only the base URL and key, and get response caching, cost-aware model routing, token and cost
attribution, budgets, prompt logging with redaction, and LLM-as-judge quality evaluation.

## Start here

| Guide | What it answers |
|---|---|
| [Architecture](ARCHITECTURE.md) | Components, request pipeline, caching, routing and failure behaviour |
| [Configuration](CONFIGURATION.md) | Every setting, default and environment override |
| [Runbook](RUNBOOK.md) | Start/stop, incidents, key rotation, backup and restore |
| [Migrations](MIGRATIONS.md) | Schema rollout, Helm Job and rollback |
| [Upgrading](UPGRADING.md) | Upgrade order, compatibility and rollback |
| [SLOs](SLO.md) | Objectives, error budgets and alert thresholds |
| [Dashboards](DASHBOARDS.md) | Health payload and Azure Monitor panels |
| [Degradation](DEGRADATION.md) | What each dependency failure does |
| [Security](SECURITY.md) | Threat model, controls and residual risks |
| [Redaction](REDACTION.md) | What is scrubbed before storage |
| [Limitations](LIMITATIONS.md) | What is not verified and what is out of scope |
| [Releasing](RELEASING.md) | SemVer policy, tags, images, SBOM and Pages |
| [Decisions](DECISIONS.md) | Why the non-obvious choices were made |
| [Demo](DEMO.md) | Three-minute walkthrough |

## Project links

- [README](https://github.com/code-amalps/Triagent#readme)
- [Changelog](https://github.com/code-amalps/Triagent/blob/development/CHANGELOG.md)
- [Roadmap](https://github.com/code-amalps/Triagent/blob/development/ROADMAP.md)
- [Contributing](https://github.com/code-amalps/Triagent/blob/development/CONTRIBUTING.md)
- [Security policy](https://github.com/code-amalps/Triagent/blob/development/SECURITY.md)
- [Benchmark report](benchmark/REPORT.md)
- [Operations rehearsal](operations/2026-12-14-p10c-rehearsal.md)

## Quick start

```bash
docker compose -f deploy/docker-compose.yml up --build
# API  http://localhost:8080
# UI   http://localhost:8081
curl -s http://localhost:8080/healthz
```

The development tenant and admin keys are in the Compose file; replace them before exposing the
gateway. See the [runbook](RUNBOOK.md) for a production-shaped install.
