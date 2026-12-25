# AGENTS.md — rules for any coding agent working in this repo

Canonical instructions: **`docs/00-MASTER_BUILD_PROMPT.md`**. Read it. This file is the short version that tools load automatically.

1. **Start every session** by reading `STATUS.md`, the tail of `PROGRESS_LOG.md` and `OPEN_QUESTIONS.md`; confirm a green build/test baseline.
2. **Work from `docs/13-BACKLOG.md`**, lowest unchecked story first. Do not add features outside `docs/01-AGENTIC-BRD.md`.
3. **Tracker discipline:** update `STATUS.md` and append to `PROGRESS_LOG.md` in the same commit as the work. Tick a story only when it meets the Definition of Done. Run `scripts/check-tracker.ps1`.
4. **Truthfulness:** never claim success you did not observe; never invent metrics, scores or deployment results. Mock-provider results are not model quality. Gates are `VERIFIED` only with evidence under `evidence/G<n>/`.
5. **Safety:** all tool calls go through the tool gateway; LLM output is untrusted; tenant comes from the token only; WriteHigh approval can't be disabled; no secrets in git/logs/responses.
6. **Data:** synthetic only. No employer, client or personal data. Use `example.test` domains.
7. **Licences:** MIT/Apache-2.0/BSD/ISC only; no MediatR, AutoMapper, FluentAssertions.
8. **Windows-first:** PowerShell 7 scripts, LF endings, Docker Desktop. No local LLM runtime.
9. **Do not ask the user questions**; apply documented defaults, log decisions, record blockers in `OPEN_QUESTIONS.md`.
10. **End every session** green, committed and pushed (or "push pending" logged), with `STATUS.md → Next actions` updated.
11. **Holdout data:** heuristics, prompts, and policies must **never** be tuned against `evals/datasets/holdout.v1.jsonl` or any other holdout file. Holdout tickets are human-written and human-labelled by the owner and are for final evaluation only; the agent never fills or edits holdout rows from demo, generated, or model output.
