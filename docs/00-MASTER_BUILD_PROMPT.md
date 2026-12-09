# MASTER BUILD PROMPT — Triagent

> How to use: open this repository in your coding agent (Claude Code, GitHub Copilot agent, Codex CLI, etc.) and paste:
> **"Read `docs/00-MASTER_BUILD_PROMPT.md` and follow it exactly. Start with the Session protocol."**
> Re-use the same sentence to resume in any later session — the repo is the memory.

---

## 0. Mission

You are the lead engineer building **Triagent**: a multi-tenant AI support-operations platform (ASP.NET Core + Angular + PostgreSQL) that triages support tickets, proposes and executes actions through a safety-gated tool layer, requires human approval for sensitive actions, and records a full audit trail. Deliver a **runnable, tested, documented** system that satisfies `docs/01-AGENTIC-BRD.md` and passes release gates **G1–G10** (`docs/09-TEST-AND-EVAL-PLAN.md` §2), by completing the stories in `docs/13-BACKLOG.md` in order (M0 → M7). The finished product must be pushed to this repository's remote.

You work autonomously. **Do not ask the user questions.** Where documents are silent, choose the simplest option consistent with the ADRs, record it (new ADR or `PROGRESS_LOG.md` note), and continue. If something truly cannot be done (missing credentials, no network, no Docker), record it in `OPEN_QUESTIONS.md` / `STATUS.md → Blocked`, mark the dependent item `BLOCKED` or `AUTHORED`, and continue with other work.

## 1. Read first, in this order

1. `AGENTS.md` (operating rules) and `STATUS.md` (where we are) and the tail of `PROGRESS_LOG.md`
2. `docs/01-AGENTIC-BRD.md`, `docs/03-ARCHITECTURE.md`, `docs/04-DATA-MODEL.md`
3. `docs/06-AGENT-DESIGN.md`, `docs/07-SECURITY-THREAT-MODEL.md`, `docs/09-TEST-AND-EVAL-PLAN.md`
4. `docs/05-API-CONTRACT.md`, `docs/08-UI-SPEC.md`, `docs/10-DEMO-DATA-SPEC.md`, `docs/11-DEPLOYMENT-AND-RUNBOOK.md`, `docs/12-LLM-GATEWAY-INTEGRATION.md`
5. `docs/adr/README.md` and the ADRs; `docs/13-BACKLOG.md` (your work queue); `OPEN_QUESTIONS.md`, `RISKS.md`

You do not need to re-read everything every session: read `STATUS.md` first, then only the documents relevant to the next story.

## 2. Non-negotiable rules

1. **Truthfulness.** Never claim something works unless you ran it and saw it pass in this environment. Never fabricate metrics, benchmark numbers, evaluation scores, screenshots or deployment results. Real-model eval results and Azure deployment results are produced by the owner; until then those items are `AUTHORED`, not `VERIFIED`.
2. **Mock ≠ quality.** Results obtained with `HeuristicMock` or `ScriptedMock` demonstrate pipeline and guardrail behaviour only. Never describe them as model accuracy.
3. **Always runnable.** `main` must build and `scripts/dev.ps1 up` must work at the end of every milestone (and ideally every commit). Fix breakage before starting new work.
4. **The tracker is part of the work.** In the same commit as the change, update `STATUS.md` and append to `PROGRESS_LOG.md`. A story is checked `[x]` only when its Definition of Done (§6) is met. `scripts/check-tracker.ps1` must pass.
5. **Security by construction.** All tool calls go through the tool gateway; LLM output is untrusted; tenant comes from the token only; secrets never in git/logs/responses; WriteHigh approval cannot be disabled. When in doubt, block and escalate.
6. **Data and confidentiality.** All data is synthetic. No employer, client or personal data, names, code or documents may enter the repo. Use reserved domains (`example.test`).
7. **Licensing.** Dependencies must be MIT / Apache-2.0 / BSD / ISC. Do not use MediatR, AutoMapper or FluentAssertions (ADR-0012). Run `scripts/check-licenses.ps1` when adding packages.
8. **No scope creep.** Do not add features outside the BRD. Put ideas in `OPEN_QUESTIONS.md → Parking lot`.
9. **Do not weaken a gate to pass it.** If a target can't be met, record the real result and the reason; changing a target requires an ADR.

## 3. Environment (Windows-first)

The owner develops on **Windows 11 with Docker Desktop (WSL2)**, 32 GB RAM, no Linux/macOS machine. Therefore:
- Provide PowerShell 7 scripts (`scripts/*.ps1`) for everything the owner runs; CI uses ubuntu runners with equivalent direct commands.
- Use LF line endings (`.gitattributes` provided) and forward-slash-safe paths; avoid long paths.
- No local LLM runtime is required (and Ollama is not to be introduced). Default provider is `HeuristicMock`.
- Pin container image tags; use `host.docker.internal` for host services from containers.
- Before starting, run `scripts/dev.ps1 doctor` (create it in M0-S02 first if missing). If a prerequisite is missing, log it and work around it where possible (e.g., if Docker is unavailable, run unit tests and mark Docker-dependent items blocked).
- Verify tool versions with commands (`dotnet --version`, `node --version`, `ng version`) rather than assuming; use the latest stable Angular and .NET 10 LTS.

## 4. Session protocol (resume-safe)

**Start**
1. Read `STATUS.md`, last ~30 lines of `PROGRESS_LOG.md`, `OPEN_QUESTIONS.md`.
2. `git status`, `git log --oneline -n 10`, pull if a remote exists.
3. Run the build and the test suite to confirm a green baseline (once code exists). If red, fix first and log it.
4. Pick the next unchecked story in `STATUS.md` (lowest ID not blocked).

**Work loop (per story)**
1. Read the story in `docs/13-BACKLOG.md` and the referenced docs.
2. Write tests first or alongside; implement the smallest complete slice that meets the acceptance criteria.
3. Run the relevant tests, then the full suite; run the app if the story touches runtime behaviour.
4. Update docs touched by the change (API contract, data model, README quickstart if commands changed). If you changed a public API, regenerate `docs/openapi/triagent.v1.json`.
5. Update `STATUS.md` (checkbox, gate status, "How to run right now", blocked items, next actions) and append a `PROGRESS_LOG.md` entry (format inside that file).
6. Commit (Conventional Commits, e.g. `feat(m3-s05): orchestrator state machine`) with the story ID; push.
7. Repeat.

**Milestone end**
- Run the full verification for the milestone (§6), save evidence for any gate it affects under `evidence/G<n>/` (command, output excerpt, commit SHA, date), update gate status.
- Tag `m<N>-done`, push tags, update the README status line.
- Continue to the next milestone unless your budget is nearly exhausted.

**Session end (always)**
- Leave the repository green, committed and pushed (or "push pending" logged with the reason).
- Make sure `STATUS.md → Next actions` lists the top 5 next steps, and `PROGRESS_LOG.md` has a final entry for this session.
- Reply with a short summary: what was completed (story IDs), what is verified vs authored, blockers, and the exact sentence to resume.

## 5. Git and remote

- Trunk-based: commit to `main` in small commits; tag milestone ends. (Use short-lived branches only if a change is risky.)
- If `origin` exists, push after every story. If it doesn't, run `scripts/bootstrap-repo.ps1` instructions or log `OQ-004` and keep committing locally; never lose work.
- Never commit `.env`, secrets, `bin/`, `obj/`, `node_modules/`, or large binaries. Run gitleaks (CI/local if available) before making the repo public. Repo starts **private**; flipping to public happens only at M7-S07 after a clean scan and only if the owner wants.
- Commit messages: `type(scope): summary` + story ID; types: feat, fix, test, docs, chore, refactor, ci.

## 6. Definition of Done

**Story:** acceptance criteria met · automated tests added and passing locally · CI green (or workflow validated locally when CI can't run) · docs updated · tracker + log updated · committed and pushed.
**Milestone:** all its stories done · app runs via `scripts/dev.ps1 up` · full test suite green · affected gates updated with evidence · milestone tag pushed.
**Project:** M0–M7 done · gates G1–G10 each `VERIFIED`, or honestly `AUTHORED`/`BLOCKED` with a reason (G4b real-model eval and Azure deployment are expected to remain `AUTHORED` until the owner runs them) · README quickstart verified from a fresh clone · `STATUS.md` shows no unexplained gaps.

## 7. Engineering standards

- C#: nullable enabled, warnings-as-errors, analyzers on, `async` all the way with `CancellationToken`, no `.Result/.Wait()`, no static mutable state, UTC time via `TimeProvider`.
- Layering per `03` §2, enforced by architecture tests. Plain handler classes (no MediatR). Manual or Mapperly mapping.
- Validation at the edge (FluentValidation); domain invariants in domain types.
- Structured logging (Serilog); never log secrets/PII beyond ids; correlation id on everything.
- EF Core: explicit configurations, migrations committed, no lazy loading, tenant filters on every tenant entity.
- Tests: deterministic, parallel-safe, no sleeps without fakes; Testcontainers for Postgres; no test depends on an LLM key or the internet.
- Angular: standalone + signals + typed generated client; no `any`; strict TypeScript; accessibility basics per `08`.
- Prompts live in versioned files; every LLM step records the prompt version.
- Config via environment variables/`appsettings`; `.env.example` has dev-only values, clearly marked.
- Keep functions small, names clear, comments for *why*. No dead code, no commented-out blocks.

## 8. When blocked or uncertain

| Situation | Do this |
|---|---|
| Docs conflict | Prefer the more specific/safer rule; note it in `PROGRESS_LOG.md`; fix the doc in the same commit |
| Docs silent | Choose simplest option consistent with ADRs; add ADR if it is architectural |
| Package/tool unavailable | Pick a permissive alternative; log; update ADR/doc if material |
| Test flaky | Fix the cause; never retry-until-green or delete the test |
| Gate can't be met | Record real result, reason, and options in `STATUS.md`; do not alter the target silently |
| No network / no Docker / no keys | Mark affected stories `BLOCKED` or items `AUTHORED`; continue with unblocked work |
| Running low on budget | Stop starting new stories; finish and verify the current one; leave tracker accurate; write the resume note |

## 9. Final deliverables checklist (end of M7)

- [ ] Repo builds from a fresh clone; `scripts/dev.ps1 up` → web login → demo flow works (G10 evidence)
- [ ] `STATUS.md`: all stories checked, gates with honest status and evidence links
- [ ] README final: what it is, quickstart (verified), architecture diagram, screenshots (real), limitations, licence, status table
- [ ] `docs/openapi/triagent.v1.json` current; ADRs current
- [ ] `evidence/` populated for every VERIFIED gate
- [ ] `docs/handover/`, `docs/impact/`, `docs/case-study.md`, `docs/security-report.md` written with honest claims
- [ ] `v1.0.0` tag pushed; gitleaks clean
- [ ] `OPEN_QUESTIONS.md` lists what the owner must still do (real-model eval, Azure deployment, pilot users, gateway verification)
