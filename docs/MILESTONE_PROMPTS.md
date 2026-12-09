# Milestone Prompts

Use the **Resume prompt** for any session. Use a milestone prompt when you want to steer the agent to a specific milestone (e.g., after a context reset).

## Resume prompt (default)

> Read `docs/00-MASTER_BUILD_PROMPT.md` and follow it exactly. Start with the Session protocol: read `STATUS.md`, verify a green baseline, then continue with the next unchecked story. Keep the tracker and log accurate. Do not ask me questions.

## First session (empty repo, plan pack only)

> Read `docs/00-MASTER_BUILD_PROMPT.md` and follow it exactly. This is the first session: complete Milestone M0 (stories M0-S01…M0-S07), make `scripts/dev.ps1 doctor` and `scripts/dev.ps1 up` work, push to the remote, tag `m0-done`, then continue to M1 until your budget is nearly used. Leave the tracker accurate.

## Milestone prompts

Pattern: *"Follow `docs/00-MASTER_BUILD_PROMPT.md`. Work on Milestone Mx only (stories listed). Finish with all affected gates updated with evidence, tag `mx-done`, push, and stop with a summary."*

| Prompt | Focus | Stories | Gates touched |
|---|---|---|---|
| M1 | Core platform | M1-S01…S11 | G5 (partial), G6 (partial) |
| M2 | Integration hub | M2-S01…S07 | G1, G9 (partial) |
| M3 | Agent execution | M3-S01…S08 | — |
| M4 | Safety layer | M4-S01…S10 | G2, G3, G5, G6 |
| M5 | Reliability | M5-S01…S06 | G8 |
| M6 | Evaluation and analytics | M6-S01…S07 | G4 (a), G4 (b) authored |
| M7 | Production readiness | M7-S01…S08 | G7, G9, G10 |

## Recovery prompts

**Build is red / tracker drifted**
> Follow `docs/00-MASTER_BUILD_PROMPT.md`. Do not start new stories. Get the build and tests green, run `scripts/check-tracker.ps1`, reconcile `STATUS.md` with reality (uncheck anything not actually done), log what you found, and push.

**Audit the claims**
> Follow `docs/00-MASTER_BUILD_PROMPT.md`. Audit `STATUS.md`, `README.md` and `docs/` for any claim not backed by a passing test or an `evidence/` file. Downgrade unverified claims to AUTHORED/IN-PROGRESS, fix the docs, and list what is still unverified.

**Review before going public**
> Follow `docs/00-MASTER_BUILD_PROMPT.md`. Run gitleaks and the licence check, scan git history for secrets, confirm no employer/client data is present, verify the README quickstart from a fresh clone, and report. Do not change repo visibility yourself.
