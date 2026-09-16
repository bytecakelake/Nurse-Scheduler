---
name: nurse-scheduler-requirements
description: 'Use for NurseScheduler domain requirements: 3-shift nurse scheduling, Avalonia/.NET 10, OR-Tools CP-SAT, Leader/General/Newbie roles, carryover, wanted-off requests, night constraints, MiniExcel monthly schedules, SQLite staff data, and NativeAOT validation.'
user-invocable: false
disable-model-invocation: false
---

# NurseScheduler Requirements

This skill contains the project's authoritative domain requirements. Apply them when designing, implementing, testing, or reviewing NurseScheduler.

## System Overview

Build a cross-platform desktop application with C#/.NET 10 and Avalonia UI using Clean Architecture. Generate fair, constraint-compliant three-shift nurse rosters with Google OR-Tools CP-SAT and seed-based randomization. All code and dependencies must be compatible with NativeAOT.

Use MiniExcel only for monthly roster schedule import/export. Staff master data, roles, and team assignments must be managed through the GUI and stored in local SQLite using SQLite.Framework. Never use Excel for staff master storage.

## Required Technology

- .NET 10 / C# 13 with NativeAOT enabled
- Avalonia UI and MVVM CommunityToolkit
- Google OR-Tools CP-SAT Solver
- MiniExcel for monthly schedule I/O only
- SQLite.Framework for local staff and confirmed schedule data
- xUnit, Rocks, and `System.ComponentModel.DataAnnotations` for validation and tests
- All Avalonia typography must use the bundled Pretendard files under `./NurseScheduler/Assets/fonts/Pretendard`

## GUI Workflow

1. Manage staff master records with GUI CRUD operations.
2. Select target year/month and enter member-specific wanted-off requests (`W`).
3. Load the previous month's final schedule for at least the last four days of work and relevant night-sequence carryover.
4. Configure Leader night-sharing delegates and a random seed.
4. Configure Leader night-sharing delegates (selecting General/Newbie staff designated to cover additional Night shifts beyond the 4-Night Leader limit) and a random seed.
5. Generate randomized CP-SAT schedule candidates and preview them.
6. Confirm the selected candidate and store it in SQLite.
7. Permit manual edits to confirmed schedules with real-time constraint validation warnings.

## Staff Model

Roles are strictly limited to:

- `Leader`: only `D`, `N`, `M`, and `OFF`; `E` is forbidden.
- `General`: `D`, `E`, `N`, `M`, and `OFF`.
- `Newbie`: `D`, `E`, `N`, `M`, and `OFF`, subject to newbie pairing rules.

Staff attributes:

- `Id`: string primary key
- `Name`: string
- `Role`: `Leader`, `General`, or `Newbie`
- `Team`: `Team1` or `Team2`
- `MaxConsecutiveDays`: integer, default 4

## Solver Inputs

The scheduling engine must accept:

- `previous_schedule`: previous month's final schedule context, including the last four days
- `staff_members`: staff loaded from SQLite.Framework
- `wanted_requests`: member-specific wanted-off requests
- `leader_night_delegates`: user-selected General/Newbie staff allowed to cover delegated Leader night shifts
- `leader_night_delegates`: user-selected General/Newbie staff designated to cover additional Night shifts beyond the Leader's 4-Night limit
- `random_seed`: seed passed to CP-SAT solver parameters

## Hard Constraints

All of the following are strict constraints, not preferences:

- Each day has exactly one Team 1 and one Team 2 worker for each of `D`, `E`, and `N`, for six assignments total.
- `M` has exactly one assignment on Mondays and Fridays and zero assignments on all other days.
- Leaders cannot receive `E`.
- Each Leader receives exactly two two-consecutive-night blocks, four `N` assignments total, with the required off pattern where applicable.
- Night shifts not covered by Leaders are assigned only to selected night delegates.
- Each Leader receives strictly four `N` assignments total per month (exactly two two-consecutive-night blocks), with the required off pattern where applicable.
- All additional Night shifts not covered by Leaders are assigned strictly to user-selected night delegates designated during schedule generation.
- Wanted-off requests are absolute and produce `OFF`/`W`.
- Working-day continuity must satisfy `C_prev + C_curr <= 4`, with mandatory `OFF` after four consecutive working days.
- No more than three consecutive `N` shifts are allowed.
- Two consecutive `OFF` days are forced immediately after every night sequence ends, including carryover effects.
- Previous-month carryover must be evaluated seamlessly.
- `E -> D` is forbidden.
- A Team 1 Newbie and a Team 2 Newbie cannot receive the same working shift (`D`, `E`, `N`, or `M`) on the same day.

## Randomization and Validation

Pass `random_seed` to the CP-SAT solver. Different seeds should produce diverse, constraint-satisfying layouts.

Before invoking the solver, verify total staff capacity and input consistency. When the model is infeasible, return a structured exception report identifying bottleneck days and conflicting constraints instead of a generic error.

## Monthly Excel I/O

MiniExcel import/export applies only to monthly schedules. Preserve these formatting requirements:

- `E`: bright orange `#FF9900`
- `N`: bright yellow `#FFFF00`
- `M`: dark navy `#2F5597` with bold white text
- Special support and `OFF`: custom highlight colors
- Bottom row: daily staffing summary counts

## NativeAOT and Validation

Keep all dependencies and code paths NativeAOT-compatible. Validate with the repository's actual solution and project paths. The source prompt lists the intended checks; in this repository the solution is `NurseScheduler.slnx` and the application project is `NurseScheduler/NurseScheduler.csproj`.

Before completion, verify role restrictions, daily staffing, wanted-off priority, carryover, night rest, shift transitions, newbie pairing, delegates, seed variation, infeasibility diagnostics, manual-edit warnings, schedule confirmation persistence, Excel round trips, Pretendard font usage, and NativeAOT publish behavior when affected.
