# ADR-0001 — Modular monolith with a separate worker host

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
One developer, part-time; the system needs async agent execution but not independent service scaling.

## Decision
Single codebase and solution, layered projects (Domain, Application, Infrastructure, Api, Worker). API and Worker run as separate processes from the same build.

## Consequences
Simple to build, test and deploy; one migration history. Module boundaries must be kept by convention and architecture tests.

## Revisit when
A concrete scaling or team-ownership reason appears (e.g., eval workloads starving the API).
