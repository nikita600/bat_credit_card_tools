# Technology choices

Decisions of the author (2026-11-17) and the reasoning. Items marked **open** are not decided.

## Decided
- **Language / runtime:** C# on .NET. Target `net10.0` (current LTS; `net8.0` support ends in November 2026). Decided 2026-11-17.
  The author's `PSXRenderer` prototype is on `net8.0` and Avalonia 11.2; code taken from it is ported.
- **UI:** [Avalonia](https://avaloniaui.net/) 12.x (12.1.6 at the start) with the Fluent theme. Decided 2026-11-17; the OpenGL control
  with the chosen GL bindings must be checked on 12 before M4. One code base for Windows, Linux and macOS.
- **Application, not a pile of scripts:** a single desktop app that is a viewer first and becomes an editor later. The format
  code is therefore a separate library that both the app and the command line tools use (see [architecture.md](architecture.md)).

## 3D / 2D rendering: OpenGL, not DirectX
DirectX is Windows only, which defeats the cross-platform goal. Avalonia hosts an OpenGL context in `OpenGlControlBase`
(on Windows it runs through ANGLE on top of Direct3D 11, so Windows users still get a native GPU path without a DirectX
dependency in our code).

- Target **OpenGL 3.3 core** (macOS stops at 4.1 and OpenGL is deprecated there, so nothing newer is assumed).
- GL bindings: **Silk.NET.OpenGL** 2.23.0 (decided 2026-11-18; only the GL API is used, no Silk windowing). `GL.GetApi` takes
  the context's `GetProcAddress` from Avalonia's `GlInterface`. Avalonia on Windows runs on ANGLE, i.e. an **OpenGL ES 3.0**
  context, not desktop GL, so the shaders are written in the syntax shared by GLSL 3.30 core and GLSL ES 3.00 and the renderer
  chooses the `#version` header from `OpenGlControlBase.GlVersion.Type`. Calls that exist only on desktop (`glClearDepth`, the
  program point size switch) are guarded. Checked offscreen (hidden GLFW window, both a 3.3 core and an ES 3.0 context) against
  the software renderer; the control inside Avalonia 12.1.6 builds, a run on the author's machine is still to confirm.
- The PS1 look (affine texture mapping, vertex snapping to a grid, 15 bit colour, nearest filtering, CLUT lookup) is done in
  shaders. The game's textures are indexed (4/8 bit + CLUT), so the shader samples the index texture and the palette
  separately; this also makes live palette editing cheap.

## Software renderer as a second backend
`PSXRenderer` (the author's earlier prototype, a separate local project: Avalonia 11.2, a CPU rasteriser drawing into a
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
