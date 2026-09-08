# Repository Agent Instructions

This repository contains the NurseScheduler desktop application. Before inspecting, planning, editing, testing, or reviewing any codebase file, you MUST read and apply:

- `.agents/skills/nurse-scheduler-development/SKILL.md`

That skill is the authoritative workflow for this repository. Treat its architecture boundaries, scheduling constraints, NativeAOT requirements, Excel/SQLite separation, decision points, and validation checklist as mandatory. When a task conflicts with those requirements or with the current project configuration, identify the conflict explicitly and preserve the stricter domain rule unless the user directs otherwise.

Do not modify generated `bin/` or `obj/` output as a solution. Keep changes focused, preserve unrelated user work, and run the narrowest relevant executable validation after each substantive edit.
