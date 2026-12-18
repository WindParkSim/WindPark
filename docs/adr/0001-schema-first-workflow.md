# ADR-0001: Schema-First Workflow & Notebook-to-Repo Source of Truth

- **Status:** Accepted
- **Date:** 2026-12-14

## Context

WindPark spans five interconnected simulation engines, seven turbine subsystems, Balance of Plant (BoP) & BESS controls, maintenance/emergency workflows, and a dense Windows 11 SCADA UI. It is being built with generative coding tools (Google Antigravity + VS Code + GitHub) backed by deep domain research stored in the **WindPark** research notebook.

Building UI panels or ad-hoc engine code before locking down entity shapes, units, and state enums causes integration drift and expensive rework across engines.

## Decision

1. Adopt a **Notebook as Research Memory / Git Repo as Source of Truth** workflow:
   - Keep exploratory domain research, trade-off discussions, and synthesis in the WindPark Google Notebook.
   - Promote settled contracts into version-controlled JSON Schemas (`schemas/`) inside this Git repository (paired with local authoring skills where configured).
2. Keep every domain schema focused and modular so changes remain small, surgical, and auditable in Git diffs.
3. Validate all schemas and declarative `data/` presets automatically via `tools/schema-validator/validate.py` and GitHub Actions CI.

## Consequences

- **Positive:** Prevents silent unit mismatches (`kW` vs `MW`, `deg` vs `rad`), eliminates UI-vs-engine drift, and lets generative coding agents edit one domain at a time safely.
- **Trade-off:** Requires keeping domain schemas and corresponding documentation in sync whenever a contract changes.
