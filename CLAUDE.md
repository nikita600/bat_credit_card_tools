# CLAUDE.md: project context

Read this first when resuming work. Details live in `docs/`.

## What this is
`bat_credit_card_tools`: cross-platform viewer (later editor) for the files of the PS1 game Batman & Robin (1998). C# / .NET,
Avalonia UI, OpenGL plus a software renderer. The sibling repository `bat_credit_card_decomp` (cloned next to this repository) is the research
and decompilation project; its `docs/file_formats/` is the source of truth for the formats. Repository names use
`snake_case`; C# namespaces use `BatTools.*`.

## Hard rules
See [docs/legal_rules.md](docs/legal_rules.md). In short: never commit disc images, the EXE, MCD/BND/STR/XA files, memory
card dumps, extracted or exported assets, or screenshots showing original assets; tests use synthetic data; keep the disclaimer
in the README; editing never writes over the source.

## Documents
- [docs/stack.md](docs/stack.md): technology choices (C#, Avalonia, OpenGL 3.3 core, software backend).
- [docs/architecture.md](docs/architecture.md): solution layout, formats / rendering / app layers, editing model.
- [docs/formats.md](docs/formats.md): readiness of each format, sync rules with the research repo.
- [docs/roadmap.md](docs/roadmap.md): milestones M0-M7.

## Notes for Claude
- Communicate with the author in Russian; code, code comments and documentation in English.
- Do not invent offsets, field meanings or file names: take them from the format docs in the research repo, or mark `TODO`
  and check against the user's disc (`disc/file_system` in the research repo is the author's local copy; read only).
- A format reader keeps unknown fields so that a write reproduces the bytes.
- Commit and push only when the user asks. At the end of a work iteration suggest a commit title in English, 8-10 words,
  imperative, capital first letter and a full stop at the end (suggest only, do not run `git commit`).
- Before every commit check `git status` for game data.
- Fixed-point and angle constants follow the research repo (12 bit angles, 1/4096 fixed point); convert to float only in the
  rendering adapters.
