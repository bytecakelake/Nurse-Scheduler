---
name: nurse-scheduler-development
description: 'Use for every codebase change in NurseScheduler: C#/.NET 10 Avalonia desktop development, MVVM/Clean Architecture, CP-SAT nurse roster constraints, SQLite staff data, MiniExcel monthly schedules, NativeAOT compatibility, testing, and validation.'
user-invocable: false
disable-model-invocation: false
---

# NurseScheduler Development

## Purpose

Apply the domain requirements in `.agents/skills/nurse-scheduler-requirements/SKILL.md` whenever inspecting, designing, editing, testing, or reviewing this repository. That skill is the authoritative domain specification; this skill defines the implementation workflow.

## Before Any Code Change

1. Read the relevant nearby implementation, model, view model, view, project file, and test/call site before editing.
2. State one local hypothesis about the behavior being changed and one cheap check that could disprove it.
3. Preserve existing user changes and local conventions. Prefer the smallest change at the owning abstraction.
4. Check the current project configuration before assuming a requested package or framework version. Do not silently downgrade or replace an existing dependency; flag incompatibilities explicitly.
5. Keep the architecture testable and NativeAOT-compatible. Avoid reflection-heavy APIs, runtime code generation, dynamic assembly loading, and unsupported serializers unless a source-generated or AOT-safe alternative is established.

## Architecture Boundaries

- Use C#/.NET 10 and Avalonia MVVM with CommunityToolkit.Mvvm.
- Keep domain scheduling rules independent from Avalonia views and persistence.
- Staff master CRUD is GUI-driven and stored in `SQLite.Framework`.
- MiniExcel is strictly limited to monthly schedule import/export; never use Excel as staff-master storage.
- Solver orchestration should accept explicit staff, wanted-off requests, previous-month carryover, delegates, and random seed inputs.
- UI code presents state and commands; it must not duplicate solver or persistence rules.
- Use icons provided by `Material.Icons.Avalonia` for Avalonia UI icons; do not create duplicate custom icon glyphs when a package icon exists.
- All Avalonia UI text must use the bundled Pretendard font files under `./NurseScheduler/Assets/fonts/Pretendard`; do not use system, package, or fallback fonts when defining application typography.

## Implementation Workflow

1. Identify the owning layer and inspect its closest tests or call sites.
2. Validate capacity and input consistency before invoking CP-SAT. Report infeasibility with structured bottleneck/conflict information rather than a generic error.
3. Model hard constraints as hard constraints. Never turn absolute requirements into soft preferences to make a schedule appear solvable.
4. Keep generated candidates separate from confirmed schedules. Confirmed schedules are persisted; manual edits run real-time constraint validation and expose warnings without bypassing domain checks.
5. Keep carryover state explicit: previous-month final schedule must provide at least the last four days of work history and relevant night sequence context.
6. When changing UI, preserve MVVM boundaries and expose loading, solver status, infeasible/error, candidate, confirmation, and validation-warning states.
7. When changing Excel I/O, preserve the monthly-schedule-only boundary and required colors: `E` `#FF9900`, `N` `#FFFF00`, `M` `#2F5597` with bold white text, plus special/off highlighting and a daily summary row.

## Decision Points

- If requirements conflict with the current code or package versions, keep the repository's current target as the compatibility baseline, document the conflict, and make the smallest explicit decision needed for the requested change.
- If a constraint makes the instance infeasible, do not weaken it. Improve pre-checks or structured diagnostics and identify the conflicting input.
- If a library API is not AOT-safe, isolate it behind a small adapter and choose a source-generated or otherwise verified alternative.
- If a request changes a shared contract, update focused tests and all affected callers before broad refactoring.

## Validation Checklist

Run the narrowest relevant executable check immediately after editing, then broaden only as needed:

- `dotnet build NurseScheduler.slnx -c Release`
- `dotnet test` for the relevant test project when tests exist
- NativeAOT publish for the affected target when publishing or trimming behavior changes
- Solver tests for role restrictions, daily staffing, wanted-off priority, no Night before wanted-off, equal monthly off distribution, carryover, night rest, transitions, newbie pairing, delegates, seed variation, and infeasibility diagnostics
- UI/manual-edit tests for real-time validation and confirmation persistence
- Monthly Excel round-trip tests for values, colors, and summary rows

Before completion, verify that no Excel path handles staff master data, no Leader receives `E`, all application typography uses `./NurseScheduler/Assets/fonts/Pretendard`, all changed public contracts have callers/tests updated, and any unverified NativeAOT or platform assumption is reported.
