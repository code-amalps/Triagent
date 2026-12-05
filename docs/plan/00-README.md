# TokenGate Plan Pack

**TokenGate** (working name, rename freely) is an OpenAI-compatible LLM gateway that adds caching, cost-aware model routing, token and cost tracking, budgets, and prompt logging with automated quality evaluation.

This pack is everything needed to build it end to end without coming back with "what's next?".

## How to use this pack

1. Create a new empty repo (suggested: `code-amalps/TokenGate`, license MIT).
2. Copy this whole folder into the repo as `docs/plan/`.
3. Open your coding agent (Claude Code, Copilot agent mode, Cursor, Cline) in the repo.
4. Paste the contents of `13-MASTER-BUILD-PROMPT.md`. The agent will build phase by phase.
5. If a session gets cut off, paste the matching prompt from `14-PHASE-PROMPTS.md` to resume that phase.
6. Tick items in `12-PROGRESS-TRACKER.md` as phases finish. The next unchecked item is always your next action.

## File index

| File | Purpose |
|---|---|
| 01-PRD-AND-SCOPE.md | Goals, non-goals, personas, MVP vs later |
| 02-ARCHITECTURE.md | Components, request flow, caching, routing, config |
| 03-TECH-STACK-AND-REPO.md | Stack, packages, solution layout, conventions |
| 04-API-SPEC.md | Public and admin API, headers, errors |
| 05-DATA-MODEL.sql | Reference schema |
| 06-BUILD-PLAN.md | Phases P0-P10 with tasks and acceptance criteria |
| 07-BENCHMARK-PLAN.md | How to produce defensible savings numbers |
| 08-TESTING-AND-CI.md | Test strategy, CI pipeline |
| 09-SECURITY-AND-PRIVACY.md | Threat model, PII, keys, retention |
| 10-CV-AND-README-KIT.md | CV bullets, README outline, demo script, interview prep |
| 11-ENGRAM-INTEGRATION.md | Optional joint benchmark with Engram |
| 12-PROGRESS-TRACKER.md | Checklist to tick as you go |
| 13-MASTER-BUILD-PROMPT.md | The end-to-end build prompt |
| 14-PHASE-PROMPTS.md | One prompt per phase for resuming |
| 15-NAME-AND-FULL-RELEASE-ADDENDUM.md | App name decision and extra tasks for a full v1.0 release (read right after 06) |

## Environment assumptions (Windows, 32 GB RAM)

- Windows 11, PowerShell, Git, .NET SDK (10 LTS preferred, 8 LTS acceptable), Node.js LTS, Docker Desktop (for Redis and optional SQL Server).
- No Linux or macOS box: CI on GitHub Actions (ubuntu-latest) covers Linux. Keep all scripts PowerShell plus a bash twin where cheap.
- Avoid heavy local model installs. A built-in **Mock provider** lets you build, test and benchmark the harness with zero cost. Use a real model (Azure OpenAI or any OpenAI-compatible endpoint) only for the final cost and quality runs.

## Rules of the road

- Mock provider first, real provider last.
- Every phase ends with passing tests, a commit, and a ticked tracker line.
- Never claim a benchmark number you did not measure. See 07-BENCHMARK-PLAN.md.
- Decisions the agent makes alone go into `docs/DECISIONS.md` (ADR style, one paragraph each).
