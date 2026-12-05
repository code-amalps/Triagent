# 11 - Optional: Engram Joint Benchmark

Purpose: turn Engram's estimated token reduction into **measured, billed** numbers using TokenGate logs. Keep Engram standalone and offline; TokenGate only observes.

## Preconditions
- TokenGate v0.1.0+ running, with tenant `engram-bench` and a key per condition (`E0`, `E1`)
- A coding-agent client that lets you set a custom OpenAI-compatible base URL (verify first: Cline, Roo Code, Continue, Cursor with custom OpenAI base URL; Copilot is usually restrictive)
- Engram installed as MCP server for condition E1 only

## Protocol
1. Pick 10-20 well-defined coding tasks on one frozen repo commit (bug fix, small feature, refactor, explain-code). Write each task prompt once, verbatim, in `bench/tasks/`.
2. For each task, run twice from a clean checkout: **E0** (agent without Engram) and **E1** (agent with Engram MCP). Randomize order. Same model, same settings.
3. Route each run through TokenGate using its own key so `x-tg-tags` or key-level attribution separates conditions.
4. Success criteria per task: tests pass or a checklist is met (decided before running). Count turns and wall time.
5. Pull from TokenGate: billed prompt tokens, completion tokens, cached prompt tokens, cost, number of calls.
6. Repeat each pair 3 times if budget allows; report per-task and aggregate with CIs.

## Report
Table per task: success E0/E1, billed input tokens E0/E1, cost E0/E1, calls, wall time. Aggregate: median and mean reduction with CI. Note that agents already use partial reads and grep, so this is a more honest baseline than "full-file ingestion".

## Claim wording
"On N coding tasks in repo R using agent A and model M, enabling Engram changed billed input tokens by X% (95% CI a-b) with task success S1 vs S2."

## Optional header tag
Engram stays offline. If you later want attribution, configure the **client** (not Engram) to add `x-tg-tags: engram` for the E1 condition.
