# P10 load test

This record is produced by `./scripts/loadtest.ps1`, which publishes the API, starts it on
loopback with SQLite, the in-memory cache, the mock provider at 0 ms latency and rate
limiting disabled, and drives a closed-loop HTTP load generator against
`POST /v1/chat/completions`. 70% of prompts repeat so the exact cache is exercised.

**These are single-machine loopback numbers with a simulated provider.** They measure
gateway overhead and stability, not production throughput or model latency. No TLS,
container, multi-instance deployment or real provider is in the path.

## Environment

| Item | Value |
|---|---|
| Recorded at (UTC) | 2026-12-12T05:07:28.7169016+00:00 |
| OS | Microsoft Windows 10.0.26300  |
| CPU | Intel64 Family 6 Model 140 Stepping 1, GenuineIntel |
| Logical processors | 8 |
| .NET SDK | 10.0.401 |
| API | `http://127.0.0.1:5099` |
| Workload | `tg-cheap`, max_tokens 64, temperature 0 |
| Concurrency | 24 |
| Measured duration | 15.014 s (plus 2 s warmup) |

## Results

| Metric | Value |
|---|---|
| Requests | 30882 |
| Throughput | 2056.94 req/s |
| Errors | 0 |
| OK responses | 30882 |
| Rate limited | 0 |
| Other non-OK | 0 |
| Mean latency | 11.66 ms |
| p50 latency | 9.79 ms |
| p90 latency | 18.702 ms |
| p95 latency | 23.276 ms |
| p99 latency | 41.917 ms |
| Max latency | 111.04 ms |
| Sampled peak API working set | 211.1 MB |

Latency is end-to-end HTTP time on loopback; it includes the gateway pipeline, SQLite
writes through the bounded channel and the zero-latency mock. The working set is sampled
every 250 ms, so the true peak can be slightly higher.

## Limitations

- A single process on one machine; no network, proxy, TLS or container overhead is measured.
- The mock provider returns immediately, so provider latency and streaming backpressure are absent.
- Rate limiting is disabled to measure the full pipeline; the rate-limit path is covered by tests.
- The cache is warm from the same prompt pool, which is the intended cache-on workload; a cold
  cache run and a real-provider run would produce different latency and cost numbers.

Re-run with `./scripts/loadtest.ps1 -Duration 15 -Concurrency 24`.
