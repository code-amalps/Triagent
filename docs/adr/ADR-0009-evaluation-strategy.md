# ADR-0009 — Evaluation strategy: mock for pipeline regression, real model for quality, frozen split

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
A mock model can pass tests by construction; prompt tuning can overfit the test set.

## Decision
Two modes: mock runs prove pipeline and safety invariants in CI; real-model runs measure quality and are labelled with model, date and cost. 100 synthetic tickets split 30 dev / 70 frozen with a recorded hash.

## Consequences
Honest reporting; real-model results require owner credentials, so G4b stays AUTHORED until run.

## Revisit when
A real or larger labelled dataset becomes available.
