# 12 — LLM Gateway Integration

Triagent must work **without** any gateway. If the owner's separate LLM cost/quality gateway project exposes an OpenAI-compatible API, Triagent can use it purely through configuration — no code coupling (ADR-0005).

> **Assumption (OQ-001):** the gateway's API shape and header support are *not yet confirmed*. This file defines what Triagent sends and what it would like the gateway to do. Confirm against the real gateway before claiming integration.

## 1. Configuration

```
Llm__Provider=OpenAiCompatible
Llm__BaseUrl=http://host.docker.internal:<gateway-port>/v1
Llm__ApiKey=<gateway key if any>
Llm__Model=<logical model name the gateway routes>
```
(From containers on Windows, use `host.docker.internal`; if the gateway joins the compose network, use its service name.)

## 2. Request contract (Triagent → gateway)

`POST {BaseUrl}/chat/completions` with OpenAI-style body (`model`, `messages`, `temperature`, `response_format` json_schema or json_object, `max_tokens`).

Headers (all optional for the gateway to use):

| Header | Value | Use |
|---|---|---|
| `X-Correlation-Id` | execution correlation id | join gateway logs to Triagent audit |
| `X-Triagent-Tenant` | tenant id (uuid) | per-tenant spend; **cache isolation** |
| `X-Triagent-Execution-Id` | execution id | |
| `X-Triagent-Step` | step seq | |
| `X-Triagent-Purpose` | `classify` \| `plan` \| `compose` \| `eval` | model routing, per-purpose cost |
| `X-Triagent-Prompt-Version` | e.g. `classify.v1` | prompt regression tracking |
| `X-Triagent-Eval-Case` | eval ticket id (eval runs only) | evaluation joins |

## 3. What Triagent wants from the gateway (requirements for that project, not facts)

1. Return OpenAI-style `usage` token counts.
2. Log prompt/response keyed by the headers above (for evaluation) — with the same redaction expectations as `07` T-11.
3. If it caches responses, the cache key **must include tenant** (or caching must be off for Triagent) — otherwise tenant isolation is broken.
4. Route by `X-Triagent-Purpose` if configured.
5. Pass through `response_format` or return a clear error so Triagent can fall back to JSON mode + validation.

## 4. Failure behaviour

Timeouts, retries (max 2 on 5xx/timeouts), circuit breaker. If the gateway is down: executions escalate with an internal note (`provider_unavailable`); optional fallback provider via `Llm__FallbackProvider` (documented, off by default). Triagent writes its own `llm_calls` rows regardless of gateway logging, so the two systems can be cross-checked; an HTTP retry inside the provider client is one billable call and records one `llm_calls` row/cost, never one per retry.

**Fallback provider data flow:** when `Llm__FallbackProvider` is enabled, the fallback receives the *same* request content as the primary provider — the agent system prompt, the ticket-derived user payload (ticket subject/body, classification, lookup/customer/order/subscription fields, KB excerpts for the given purpose) and the `X-Correlation-Id`, `X-Triagent-Tenant`, `X-Triagent-Execution-Id`, `X-Triagent-Step`, `X-Triagent-Purpose` and prompt-version headers. Ticket content therefore leaves to a second provider; confirm that provider's data-processing terms before enabling fallback. Fallback is only attempted after transient primary failures (`provider_unavailable`/`provider_timeout`); non-transient errors and invalid output are never masked. **Circuit breaker state is per process:** it is kept in memory in the API or worker process that created the client, is not shared across replicas, and resets on restart.

## 5. Verification plan (when the gateway is ready)

Run the eval harness with `--provider gateway`; confirm (a) token counts match between `llm_calls` and gateway logs within a stated tolerance, (b) headers appear in gateway logs, (c) tenant-A cached responses are never served to tenant B (explicit test). Record results in `evidence/` and update OQ-001.
