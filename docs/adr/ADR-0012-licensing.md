# ADR-0012 — Licensing: MIT project license; permissive dependencies only

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
Portfolio project intended to be public; some popular .NET packages moved to commercial licences.

## Decision
MIT for Triagent. Allowed dependency licences: MIT, Apache-2.0, BSD, ISC. Avoid MediatR, AutoMapper, FluentAssertions. Exceptions need an ADR.

## Consequences
Clean public repo; slightly more manual code.

## Revisit when
Owner chooses a different project licence.
