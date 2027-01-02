# Release Checklist

This checklist is for publishing `com.forkhorizon.nexus.unity` as an open source Unity Package Manager package.

## Release Identity

- Package id: `com.forkhorizon.nexus.unity`
- Public repository: `https://github.com/ForkHorizon/NexusUnity.git`
- License: `MIT`
- Latest public version: `1.8.0`
- Minimum Unity version: `6000.3`

## Development Versioning

Between public releases, keep `package.json` at the latest shipped version unless maintainers intentionally publish a prerelease tag. Do not bump the Unity package version for every fix merged to development.

Public contribution flow:

- Feature branches and contributor pull requests target `development`.
- `main` is release-only and should be protected from direct contributor pushes.
- Direct pushes to `main` and `development` are blocked for everyone, including maintainers.
- Maintainers promote reviewed `development` changes to `main` only through a release pull request.
- GitHub runs closing keywords (`Closes #n`) only when a change reaches `main`, the default branch, so issues close at the release and not at the merge into `development`.

Use `CHANGELOG.md` as the source of truth during development:

- Add user-visible behavior, API, documentation, and validation changes under `[Unreleased]`.
- Keep compatibility notes and migration guidance in the docs while the work is unreleased.
- Prepare the next semantic version only when cutting a release branch or release commit.

Unity Package Manager requires `MAJOR.MINOR.PATCH` in `package.json`, for example `1.8.0`. GitHub release tags, titles, and announcements use the same semantic version, for example `v1.8.0`.

When preparing the release, choose the version by semantic versioning:

- Patch: compatible bug fixes and documentation corrections only.
- Minor: backward-compatible public API additions, new tool options, or notable workflow improvements.
- Major: breaking public contracts or required migration work.

## Pre-release Checks

1. Verify `package.json`:
   - `name` is `com.forkhorizon.nexus.unity`.
   - `version` matches the Unity package version, currently `1.8.0`.
   - `license` is `MIT`.
   - Repository, documentation, changelog, and license URLs point to the public repository.
2. Verify docs:
   - `README.md` install command uses the public Git URL.
   - `DOCUMENTATION.MD` version and security model match the code.
   - `API_REFERENCE.MD` matches raw `list_tools` and MCP bridge schemas.
   - `CHANGELOG.md` contains the release entry.
   - `SECURITY.md` and `CONTRIBUTING.md` are present.
3. Verify package contents:
   - Include `Editor/`, `Runtime/`, `README.md`, `DOCUMENTATION.MD`, `API_REFERENCE.MD`, `CHANGELOG.md`, `LICENSE.md`, `SECURITY.md`, `CONTRIBUTING.md`, and required `.meta` files.
   - Exclude `.soma/`, `graphify-out/`, `.jules/`, `.DS_Store`, `__pycache__/`, `*.pyc`, Unity `Library/`, temporary validation projects, native bridge binaries without source/build instructions, and `.meta` files under Unity-ignored `~` folders.
4. Verify security posture:
   - Server binds to loopback only.
   - Origin validation rejects non-loopback origins.
   - Request payload limits are enforced for HTTP and WebSocket paths.
   - File writes remain inside the Unity project root.
5. Run validation:
   - The `CI Scope` check passes on the release pull request. Edits or moves of existing tests need owner approval in the CI Scope Inbox first.
   - Unity package compile.
   - Editor tests for path security, server port behavior, API contract, consolidated managers, and bridge contract consistency.
   - `python3 -m unittest discover -s Editor/tests -t Editor` for the Python bridge unit test suite.
   - `bash scripts/prepush-validate.sh --quick` for static package validation.
   - `bash scripts/prepush-validate.sh --integration` when a local Unity project is available.
   - Public API stress audit comparing raw `list_tools` with the MCP bridge catalog and exercising mutating tools in a disposable namespace.
   - Optional project auditor/lint pass.
6. Check the issues before the release pull request is merged:
   - List every `Closes` and `Refs` since the last tag (commit messages and pull request texts) in the release pull request, and check each `Closes` against the code. If part of an issue is still open, list it as `Refs`; a `Closes` in a commit message closes it anyway, so reopen it after the merge.
   - After the merge, check that exactly the listed `Closes` issues are closed, and comment on each `Refs` issue what the release already changed.

## Tagging

Use a semantic GitHub release tag matching the package version:

```bash
git tag vX.Y.Z
git push origin vX.Y.Z
```

The patch component is always included in public tags. Reserve patch bumps for urgent compatible fixes, and do not push tags until the public repository contents and release notes have been reviewed.

## Release Pull Request

Release changes flow through a final pull request into `main`.

1. Create a release PR from `development` or `release/*` to `main`.
2. Confirm the `CI Scope` check passes, and run Unity compile and the EditMode suite locally (they are not part of the check).
3. Resolve all review conversations.
4. Merge the release PR manually.
5. Create and push the matching GitHub release tag, publish the GitHub release, then merge `main` back into `development`.

## Post-release Smoke Test

Install into a clean Unity project with Package Manager using:

```text
https://github.com/ForkHorizon/NexusUnity.git
```

Then verify:

- `Window > Nexus Unity` opens.
- Server starts on `127.0.0.1:8081` or the configured loopback port.
- `get_server_status` returns a valid JSON-RPC response.
- `Auto Setup` for one client puts the bridge into the project root, and `python3 nexus_unity_bridge.py` starts there.
