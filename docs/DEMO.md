# Three-minute demo

The dashboard screenshots in `docs/img/` were captured from a local run with the mock provider
and the development data set. They are product screenshots, not benchmark evidence.

## Before you start

```powershell
# API on :8080 (starts Redis Stack when Docker is available)
./scripts/dev-up.ps1
./scripts/seed.ps1

# Dashboard dev server on :4200 in a second shell
cd web/tokengate-ui
npm ci
npm start

# Optional: a fresh mock benchmark report
./scripts/bench.ps1
```

Open `http://localhost:4200` (development UI) or `http://localhost:8081` (compose UI). Sign in
with the admin key from `appsettings.json` (`tg_admin_dev_only_change_me`).

## Script

**0:00 — Problem.** "Three apps, one provider bill, no idea which feature or team caused it."
Show the OpenAI SDK pointing at TokenGate by changing only `base_url` and the key.

**0:20 — Send traffic.** Run the sample client or `curl` a few `tg-auto` requests. Point out the
`x-tg-cache`, `x-tg-model-used` and `x-tg-cost-usd` headers on the response.

**0:45 — Dashboard overview.** Show spend by team/feature/model, request volume, cache hit ratio
and estimated savings. Switch between light and dark theme.

**1:15 — Routing.** Open the routing screen. Show `tg-auto`: extraction goes to the cheap
deployment, reasoning to the premium one. Show a request with `x-tg-tags: extraction` and the
deployment it chose. Mention the fallback chain and circuit breaker.

**1:45 — Budget.** Open budgets. Show the 80% soft alert and the hard stop returning
`429 budget_exceeded`. Explain that the gate is server-side and cannot be bypassed with headers.

**2:10 — Evaluation.** Open evaluations. Show a judged pair with cost and quality deltas and the
confidence interval. Be explicit that the sample is synthetic and that a real-model run is
required before quoting quality.

**2:40 — Evidence and limits.** Show `docs/benchmark/REPORT.md`: six conditions, three seeds,
bootstrap CIs, false-reuse checks. Repeat the honest caveat: mock provider, synthetic labels, no
production claim. Close with the architecture diagram and the security/limitations docs.

## Screenshot map

| Screen | File |
|---|---|
| Login | `docs/img/dashboard-login.jpg` |
| Setup | `docs/img/dashboard-setup.jpg` |
| Overview (light / dark) | `docs/img/dashboard-overview-light.jpg`, `dashboard-overview-dark.jpg` |
| Spend | `docs/img/dashboard-spend.jpg` |
| Requests | `docs/img/dashboard-requests.jpg` |
| Cache and routing | `docs/img/dashboard-cache-routing.jpg` |
| Budgets | `docs/img/dashboard-budgets.jpg` |
| Evaluations | `docs/img/dashboard-evaluations.jpg` |
| Access and keys | `docs/img/dashboard-access.jpg` |
| Audit log | `docs/img/dashboard-audit.jpg` |
| Settings | `docs/img/dashboard-settings.jpg` |

## Recording tips

- Use a 1440×900 window and hide personal browser chrome.
- Keep the terminal font large enough to read at 1080p.
- Do not speed up the routing or budget segments; they are the point of the demo.
- End on the limitations slide rather than on a headline number.
