# Repository Agent Instructions

This repository contains the NurseScheduler desktop application. Before inspecting, planning, editing, testing, or reviewing any codebase file, you MUST read and apply:

- `.agents/skills/nurse-scheduler-requirements/SKILL.md`
- `.agents/skills/nurse-scheduler-development/SKILL.md`

The requirements skill is the authoritative domain specification. The development skill is the authoritative implementation workflow. Treat both skills' architecture boundaries, scheduling constraints, NativeAOT requirements, Excel/SQLite separation, decision points, and validation checklist as mandatory. When a task conflicts with those requirements or with the current project configuration, identify the conflict explicitly and preserve the stricter domain rule unless the user directs otherwise.

Do not modify generated `bin/` or `obj/` output as a solution. Keep changes focused, preserve unrelated user work, and run the narrowest relevant executable validation after each substantive edit.
