# Contributing

Use synthetic data only. Use `example.test` domains and never commit `.env`, credentials, customer data, build output, or local databases.

## Work flow

1. Read `AGENTS.md`, `STATUS.md`, the latest `PROGRESS_LOG.md` entry, and `OPEN_QUESTIONS.md`.
2. Pick the lowest unchecked story in `docs/13-BACKLOG.md` and stay within `docs/01-AGENTIC-BRD.md`.
3. Add or update tests for behavior changes. Run `./scripts/dev.ps1 test`, `./scripts/check-licenses.ps1`, and `./scripts/check-tracker.ps1` as applicable.
4. Update `STATUS.md` and append to `PROGRESS_LOG.md` in the same change. Use `AUTHORED` when code is written but required verification is unavailable; never call it `VERIFIED` without committed evidence.
5. Use a Conventional Commit with the story ID, for example `feat(m0-s05): enforce tracker integrity`.

## Technical rules

- Target .NET 10 and use PowerShell 7 for developer scripts.
- Preserve tenant boundaries, approval gates, correlation IDs, and auditability.
- Keep dependency licenses to MIT, Apache-2.0, BSD, or ISC. Do not add MediatR, AutoMapper, or FluentAssertions. Run `./scripts/check-licenses.ps1` after changing packages.
- Do not add a local LLM runtime. Default to synthetic fixtures and the mock provider.

## Local setup

Run `./scripts/dev.ps1 doctor` for prerequisites. `./scripts/dev.ps1 up` and `./scripts/dev.ps1 verify` require Docker Desktop; the quickstart remains unverified until owner verification is recorded in `STATUS.md`.
