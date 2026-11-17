# Technology choices

Decisions of the author (2026-11-17) and the reasoning. Items marked **open** are not decided.

## Decided
- **Language / runtime:** C# on .NET. Target `net8.0` (LTS, what the author's `PSXRenderer` prototype already uses); a newer LTS
  can be adopted later without changes to the layout. **open:** whether to move to `net10.0` right away (SDK 10 is installed locally).
- **UI:** [Avalonia](https://avaloniaui.net/) 11.x with the Fluent theme. One code base for Windows, Linux and macOS.
- **Application, not a pile of scripts:** a single desktop app that is a viewer first and becomes an editor later. The format
  code is therefore a separate library that both the app and the command line tools use (see [architecture.md](architecture.md)).

## 3D / 2D rendering: OpenGL, not DirectX
DirectX is Windows only, which defeats the cross-platform goal. Avalonia hosts an OpenGL context in `OpenGlControlBase`
(on Windows it runs through ANGLE on top of Direct3D 11, so Windows users still get a native GPU path without a DirectX
dependency in our code).

- Target **OpenGL 3.3 core** (macOS stops at 4.1 and OpenGL is deprecated there, so nothing newer is assumed).
- GL bindings: **Silk.NET.OpenGL** or the OpenTK bindings (**open**); Avalonia's own `GlInterface` is a low level fallback.
- The PS1 look (affine texture mapping, vertex snapping to a grid, 15 bit colour, nearest filtering, CLUT lookup) is done in
  shaders. The game's textures are indexed (4/8 bit + CLUT), so the shader samples the index texture and the palette
  separately; this also makes live palette editing cheap.

## Software renderer as a second backend
`PSXRenderer` (the author's earlier prototype, `D:\Repositories\PSXRenderer`: Avalonia 11.2, a CPU rasteriser drawing into a
bitmap, `Model3D` / `Texture2D` / `Ps1RenderControl`) stays useful as:
- a reference for the exact PS1 look (rounding, affine mapping) to compare the GPU output against;
- a fallback where no OpenGL context is available (remote desktop, CI, thumbnails);
- a way to render preview images headlessly (for tests and thumbnails).

Both backends sit behind one interface (see [architecture.md](architecture.md)).

## Other libraries (proposals, **open**)
| Need | Proposal |
|------|----------|
| Audio playback of decoded SPU ADPCM | decode to PCM with our own decoder, play through a small cross-platform backend (OpenAL via Silk.NET is the candidate) |
| PNG export | `SixLabors.ImageSharp`, or Avalonia's `WriteableBitmap` plus a small own PNG writer |
| glTF export | `SharpGLTF` |
| Tests | xUnit, synthetic fixtures only (see [legal_rules.md](legal_rules.md)) |
| MVVM | `CommunityToolkit.Mvvm` |
| Docking / panels | plain Avalonia layouts first; a docking library only if the editor needs it |

## Why not the alternatives
- **Python + a GUI toolkit:** fine for scripts (the decomp repo uses it), but the author wants an editor with a real 3D view and
  cross-platform packaging; C# + Avalonia gives that with one language for UI and format code.
- **Web (three.js):** good 3D, but file access, big binary editing and saving back to disc images are awkward.
- **Unity / Godot:** heavy dependencies and a different asset model; the format layer would still have to be written separately.
