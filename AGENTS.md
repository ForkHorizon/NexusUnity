# Agent Instructions: NexusUnity

## Repository Scope

This directory is the canonical Nexus Unity package repository.

Use this directory for all Nexus Unity package work:

- Branches, commits, pushes, pull requests, and issue fixes.
- Package source, bridge source, tests, changelog, README, and documentation.
- GitHub issue/PR work for `ForkHorizon/NexusUnity`.

The Unity test project is the sibling `../Harness`, which installs this package as `"file:../../NexusUnity"` (workspace guide: `../AGENTS.md`).

Use the Harness to run the Unity Editor, MCP server, scenes, `unity_lint_project`, and live package validation. Do not modify Harness files unless the user explicitly asks for harness work.

The package must work from `Packages/` (git URL, `file:`, embedded): never assume `Assets/NexusUnity`. Locate package files with `PackageInfo.FindForAssembly`; tests use `TestPaths.PackageRoot`.

## Branching

- Base branch: `development`.
- Verify the real branch names before creating history.
- Do not auto-push.

## Required Package Updates

When package behavior or public API changes, keep these aligned:

- `CHANGELOG.md`
- `README.md`
- `DOCUMENTATION.MD`
- `API_REFERENCE.MD` when tool contracts or public API shapes change
- Relevant tests under `Tests~/` or `Editor/tests/`

## Validation

Fast package validation:

```bash
PYTHONDONTWRITEBYTECODE=1 scripts/prepush-validate.sh --static-only
```

Compile and run EditMode tests in a throwaway project per Unity version (consumer-style install):

```bash
scripts/unity-test.sh [VERSION|all] [TEST_FILTER]
```

It stops its own Unity above 8 GB of memory or after 30 minutes per version and fails. `NEXUS_TEST_MEMORY_GB` and `NEXUS_TEST_TIMEOUT_MIN` change these limits; every run prints its time and peak memory.

For Unity-facing behavior, also use the running test harness through MCP tools such as `unity_wait`, `unity_lint_project`, and `unity_editor_controller`.

Clean generated Python caches before validation if needed; `__pycache__` or `*.pyc` files are not part of package changes.

## Graphify

The knowledge graph lives at the workspace root (`../graphify-out/`), covering this package and the Harness test scripts. It is refreshed automatically (AST-only) after each Claude turn in the workspace; manually: `cd .. && graphify update .`. See `../AGENTS.md`.

Project memory (projectmem) lives at the workspace root, not in this repo: see `../AGENTS.md`.
