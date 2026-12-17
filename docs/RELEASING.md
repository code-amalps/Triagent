# Versioning and releases

## Semantic versioning

TokenGate follows [Semantic Versioning 2.0.0](https://semver.org/spec/v2.0.0.html). A release
tag is `v<major>.<minor>.<patch>` and the same version is published to:

- the .NET assemblies (`/healthz` and `/admin/v1/system/health`),
- the dashboard footer (read from `/healthz`),
- the GHCR API and dashboard images (`1.2.3`, `1.2`, `1`, `sha-…`),
- the GitHub Release and its SBOM/provenance attestations,
- the documentation site.

| Change | Version bump |
|---|---|
| New endpoint, setting, dashboard page or backward-compatible behaviour | minor |
| Backward-compatible fix, performance or documentation correction | patch |
| Removed/renamed endpoint or setting, changed response shape, changed defaults that alter cost or routing, a database change that cannot be rolled back by restoring the previous image | major |
| Pre-release candidate | `vX.Y.Z-rc.N` |

Milestone tags (`p0-done` … `p10d-done`) are **internal build markers**. They are not SemVer
releases and do not publish images or notes. Only `v*` tags do.

### What the version covers

- **API:** HTTP paths, request/response fields, status codes, error `type`/`code` values and the
  `x-tg-*` headers.
- **Configuration:** keys under `TokenGate.Core.Configuration`, environment variables and the
  documented defaults.
- **Database:** EF Core migrations. A minor release may add tables/columns and indexes; it must
  not require a destructive change. A major release may require a migration guide and a
  backup/restore rollback.
- **Deployment:** image names, Helm values and Bicep parameters.
- **Not covered:** internal types, log message wording, benchmark numbers, the exact dashboard
  layout and provider behaviour outside the gateway's control.

### Deprecation

- Announce a removal in `CHANGELOG.md` and `docs/UPGRADING.md` at least one minor release before
  it happens.
- Keep the old path working during the deprecation window; log a warning once per process rather
  than per request.
- Remove it only in the next major release.

## Release process

1. **Prepare** on `development`:
   - move `CHANGELOG.md` entries from `Unreleased` into the new version with the date;
   - bump `<Version>` in `Directory.Build.props` (the tag is the source of truth, but the
     property keeps local builds honest);
   - update `docs/UPGRADING.md` if the release needs operator action;
   - confirm the README status table matches the phase plan.
2. **Verify** the exact commit:
   ```bash
   dotnet build TokenGate.sln -c Release
   dotnet test TokenGate.sln -c Release --no-build
   dotnet format TokenGate.sln --verify-no-changes --no-restore
   cd web/tokengate-ui && npm ci && npm run build && npm test -- --watch=false
   ```
   Also run `./scripts/verify-operations.ps1 -Configuration Release` when backup, migration or
   startup code changed.
3. **Tag and push**:
   ```bash
   git tag -a v1.0.0 -m "TokenGate 1.0.0"
   git push origin development
   git push origin v1.0.0
   ```
   The first 1.0.0 release only: the old milestone tag is force-updated to the P10d commit once
   (D077), because it predates the release workflow and published no artifacts. Later releases
   never move a published tag.
4. **The tag triggers `.github/workflows/release.yml`**:
   - builds and tests the tagged commit;
   - builds multi-arch API and dashboard images and pushes them to GHCR with
     `provenance: mode=max` and an SBOM;
   - creates the GitHub Release with generated notes and the image digests;
   - the docs workflow rebuilds and deploys the GitHub Pages site.
5. **Check the release**:
   ```bash
   docker buildx imagetools inspect ghcr.io/code-amalps/tokengate-api:1.0.0
   docker pull ghcr.io/code-amalps/tokengate-api:1.0.0
   gh release view v1.0.0
   gh attestation verify oci://ghcr.io/code-amalps/tokengate-api:1.0.0 --owner code-amalps
   ```
   Open the release URL and the Pages URL before announcing.
6. **Post-release**: keep the previous minor image available for rollback; do not delete it.

## If a release is wrong

- **Image or note problem, code is fine:** publish a new patch tag. Do not move or delete a
  published tag; caches and downstream pins would silently change.
- **Code problem:** publish a patch release with the fix. A revert is a normal commit.
- **Security problem:** follow the private advisory process in [SECURITY.md](SECURITY.md);
  publish the patched version and a coordinated advisory.

## Required repository settings

These are one-time settings in the GitHub UI; they are not stored in the repository. The
`code-amalps/Triagent` repository is already configured this way; the list is the prerequisite for
forks and mirrors:

- Actions → General → Workflow permissions: read and write (the release workflow needs
  `contents: write` and `packages: write`; the job-level permissions are already declared).
- Pages → Build and deployment → Source: **GitHub Actions**, site
  `https://code-amalps.github.io/Triagent/`. Enable Pages **before** the first tag, otherwise
  `.github/workflows/docs.yml` builds the site but cannot deploy it.
- Environments → `github-pages` → Deployment branches and tags: allow the default branch and a
  `v*` tag pattern. The default single-branch policy rejects tag deployments even though the
  build succeeds.
- Packages: allow the repository to publish `tokengate-api` and `tokengate-ui`.
- Branch protection on `main`/`development`: require the CI jobs and at least one review.

## Manual fallback

If Actions is unavailable, build the images locally with the same build arg and labels:

```bash
VERSION=1.0.0
docker build -f src/TokenGate.Api/Dockerfile --build-arg VERSION=$VERSION \
  -t ghcr.io/code-amalps/tokengate-api:$VERSION .
docker build -f web/tokengate-ui/Dockerfile \
  -t ghcr.io/code-amalps/tokengate-ui:$VERSION web/tokengate-ui
```

Push them, then create the Release from the tag. Record in the release notes that the SBOM and
provenance attestations were not produced by the workflow for that build.
