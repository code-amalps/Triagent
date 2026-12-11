# 12 - Progress Tracker

Your next action is always the first unchecked box.

## Setup
- [x] Decide final app name (see 15-NAME-AND-FULL-RELEASE-ADDENDUM.md, section A) and check availability
- [x] Create repo with that name, MIT license
- [x] Copy this pack to `docs/plan/`
- [ ] Install: .NET SDK, Node LTS, Docker Desktop, Git (Docker pending; optional for dev)
- [ ] Decide provider for real runs (Azure OpenAI or other) and set a spend cap

## Phases
- [x] P0 Foundations (tag p0-done)
- [x] P1 Core proxy (tag p1-done)
- [x] P2 Usage, pricing, persistence (tag p2-done)
- [x] P3 Exact cache (tag p3-done)
- [x] P4 Routing, fallback, resilience (tag p4-done)
- [x] P5 Budgets and alerts (tag p5-done)
- [x] P6 Angular dashboard (tag p6-done)  **MVP**
- [x] P6b Dashboard auth, tenant and user management, audit log (tag p6b-done, release v0.1.0)
- [x] P7 Logging, redaction, evaluation (tag p7-done)
- [x] P7b Data export and API docs (tag p7b-done)
- [x] P8 Semantic cache, trimming, token policies (tag p8-done)
- [ ] P8b Compatibility hardening and matrix
- [ ] P9 Benchmark harness and report
- [ ] P10 Hardening, deployment, docs
- [ ] P10b Multi-instance and Kubernetes (Helm)
- [ ] P10c Operations and production readiness
- [ ] P10d Release engineering and community (release v1.0.0)
- [ ] P11 (optional) Engram joint benchmark

## Publishing
- [ ] README with screenshots and benchmark table
- [ ] Demo video or GIF
- [ ] CV bullets filled with measured numbers only
- [ ] LinkedIn post
- [ ] Cross-link with Engram README

## If stuck
- Test failing and cause unclear: paste failing test output and the phase prompt back to the agent, ask for root-cause before fix.
- Scope creeping: re-read `01-PRD-AND-SCOPE.md` non-goals.
- Agent drifted from the plan: re-paste `13-MASTER-BUILD-PROMPT.md` rules section and point it at the current phase in `06-BUILD-PLAN.md`.
