# P1 gateway overhead measurement

Date: 2026-12-05
Machine: Windows 11, .NET SDK 10.0.401, Release build.
Provider: Mock provider with **0 ms** simulated latency and 0 ms chunk delay, so the measured
number is gateway plus in-process test-host overhead.

## Method

`tests/TokenGate.Api.Tests/OverheadProbeTests` starts the API with `WebApplicationFactory`,
warms up with 5 streaming requests, then measures 30 streaming requests. Time-to-first-byte is
the interval from sending the request to reading the first `data:` line. The test asserts the
p95 stays below 10 ms.

## Result

| Metric | Value |
|---|---|
| p50 TTFB overhead | 1.02 ms |
| p95 TTFB overhead | 3.45 ms |
| Samples | 30 |
| Assertion | p95 < 10 ms (passing) |

This excludes network time. A loopback measurement through Kestrel is higher because Windows
timer granularity inflates the Mock provider's `Task.Delay`, so it is not a clean overhead
number. The in-process measurement isolates the gateway path.

Reproduce:

```powershell
dotnet test tests/TokenGate.Api.Tests -c Release --filter "FullyQualifiedName~OverheadProbe" --logger "console;verbosity=detailed"
```
