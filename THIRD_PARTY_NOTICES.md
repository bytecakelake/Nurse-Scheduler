# Third-Party Notices

The project's own source code is licensed under Apache-2.0 (see `LICENSE`).
The materials below are bundled in this repository and remain under their own
licenses.

## .NET agent skills (`.agents/plugins/`)

- Source: .NET skills, copyright .NET Foundation and Contributors
  (https://github.com/dotnet/skills).
- License: MIT. The full text is in `.agents/plugins/LICENSE`.
- Only a subset of the upstream plugins is bundled; plugins not relevant to
  this desktop application (ASP.NET Core, test migration, template engine)
  were removed.
- These files are development-time agent instructions and are not part of the
  distributed application.

## Pretendard font (`NurseScheduler/Assets/fonts/Pretendard/`)

- Copyright (c) 2021, Kil Hyung-jin (https://github.com/orioncactus/pretendard),
  with Reserved Font Name 'Pretendard'. Includes glyphs derived from Adobe
  Source Sans/Source Han Sans, copyright Adobe, with Reserved Font Name 'Source'.
- License: SIL Open Font License 1.1. The full text is in
  `NurseScheduler/Assets/fonts/Pretendard/LICENSE.txt`.
- The fonts are bundled unmodified and are not sold on their own.

## NuGet dependencies

Dependencies are restored from NuGet and keep their own licenses (MIT or
Apache-2.0 for the packages referenced by the application). The
`AvaloniaUI.DiagnosticsSupport` package is referenced for Debug builds only and
is excluded from Release output.
