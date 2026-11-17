# bat_credit_card_tools

Unofficial asset viewer and (later) editor for a 1998 PlayStation (PS1) game. No assets included, bring your own disc.

> **Status:** planning. No code yet; the documents in [docs/](docs/) fix the scope, rules and architecture.

## Disclaimer

- This is a fan reverse-engineering project made for research, education and game preservation.
- It is **not affiliated with, endorsed by, or connected to** the original developers, publishers, or any rights holders. All trademarks and copyrights belong to their respective owners.
- This repository contains **no game assets, no disc images, no original executables and no proprietary SDK files**. Screenshots and sample files taken from the game are not stored here either.
- To use these tools you need **your own legally obtained copy** of the original game. The tools only read your files; nothing is uploaded anywhere.

## What this is

A cross-platform desktop application (C# / .NET, Avalonia UI, OpenGL or a software renderer) that opens the files of the game
and shows them: archives, textures, models with skeletons and animations, maps, level descriptors, sounds, text, demos and
memory card saves. The long-term goal is to **edit** them and write the result back in a form the game accepts.

The file formats are researched in the sibling repository
[`bat_credit_card_decomp`](../bat_credit_card_decomp) (`docs/file_formats/`). This repository only implements them.

## Documents

| Document | Content |
|----------|---------|
| [docs/legal_rules.md](docs/legal_rules.md) | What may and may not be committed or shown |
| [docs/stack.md](docs/stack.md) | Technology choices and the reasons behind them |
| [docs/architecture.md](docs/architecture.md) | Solution layout, layers, rendering, editing model |
| [docs/formats.md](docs/formats.md) | Which formats are ready to be implemented, how the format docs are kept in sync |
| [docs/roadmap.md](docs/roadmap.md) | Milestones from the first viewer to an editor |

## Getting started

Not available yet. The intended flow:
1. Dump your own disc to a folder (or point the tool at the image / the extracted `file_system` directory).
2. Open the folder in the application.
3. Browse, export (PNG, WAV, glTF, JSON) and, once editing exists, save changes as a **new** file or image, never over the source.

## License

TBD. Own code only; nothing here grants rights to the original game.
