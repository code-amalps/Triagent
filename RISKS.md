# Risks

| ID | Risk | Likelihood | Impact | Mitigation | Status |
|---|---|---|---|---|---|
| R-01 | Scope too large for one part-time developer | High | High | Milestones each runnable; cut stories before quality; parking lot; ADRs prevent re-debating | Open |
| R-02 | Real-model eval not run → no quality claims possible | Medium | Medium | Mock regression proves pipeline/safety; G4b clearly `AUTHORED`; CV claims restricted to measured items | Open |
| R-03 | Mock results mistaken for model accuracy | Medium | High | Report banners, ADR-0009, README wording, audit prompt in `MILESTONE_PROMPTS.md` | Open |
| R-04 | Docker/WSL2 or Testcontainers problems on Windows | Medium | Medium | `doctor` script; clear errors; unit-test layer independent of Docker | Open |
| R-05 | Angular/.NET version drift breaks generated code or APIs | Medium | Low | Verify versions with commands; pin via lock files/`global.json` | Open |
| R-06 | Employer/client confidential content leaks into the repo | Low | High | Synthetic data only; AGENTS.md rule; pre-public review prompt; gitleaks | Open |
| R-07 | Prompt-injection or tenant-isolation bug discovered late | Medium | High | Security suites in M4 before any UI polish; SEC-001 enumerates all endpoints automatically | Open |
| R-08 | Agent marks work done that isn't | Medium | High | Tracker check script; evidence rule for gates; audit prompt | Open |
| R-09 | Gateway integration assumptions wrong | Medium | Low | Works without gateway; OQ-001; verification plan in `docs/12` | Open |
| R-10 | Dependency licence changes/commercial packages sneak in | Low | Medium | `check-licenses.ps1`; ADR-0012 | Open |
