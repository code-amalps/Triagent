# ADR-0005 — LLM provider abstraction; OpenAI-compatible; mock by default; gateway via configuration

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
Real keys may be unavailable during build; the owner has a separate gateway project; providers change.

## Decision
ILlmClient with HeuristicMock (default), ScriptedMock (tests), OpenAiCompatible, AzureOpenAi. The owner's gateway is used by pointing OpenAiCompatible at it. No code dependency on the gateway.

## Consequences
Whole app runs offline; guardrails are tested independent of any model; mock results must never be presented as model quality.

## Revisit when
The gateway offers capabilities Triagent needs beyond OpenAI compatibility.
