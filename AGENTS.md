# Agent Instructions

NurseScheduler is an Avalonia/.NET 10 desktop app that builds three-shift nurse rosters with OR-Tools CP-SAT and ships as NativeAOT builds via Velopack.

Before planning, editing, testing, or reviewing code, read:

- `docs/requirements.md`: the domain specification (roles, shifts, hard constraints, Excel format). It is authoritative; if code disagrees with it, the document wins.
- `docs/development.md`: architecture boundaries, working rules, validation, OR-Tools native build.
- `docs/releasing.md`: only when touching versions, packaging, or `.github/workflows/release.yml`.

Non-negotiable rules:

- Never relax a hard constraint into a soft preference to make a roster solvable; improve pre-checks and diagnostics instead.
- Keep code and dependencies NativeAOT-compatible.
- Staff data lives in SQLite only; MiniExcel is for monthly roster import/export only.
- Generated and imported rosters are saved automatically with no confirm step, and rosters are not editable cell by cell. Ask before replacing a saved month, never delete a saved roster before its replacement exists, and keep the `ConfirmedScheduleEntity` table and its `IsManualEdit` column for older database files.
- Keep changes focused, preserve unrelated changes in the working tree, follow local conventions, never edit `bin/` or `obj/`, and run the narrowest relevant build/test after each substantive edit.
- Project documents are written in Korean.
