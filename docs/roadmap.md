# Roadmap

Milestones in order. Each one ends with something usable; editing comes last because it needs the round-trip guarantees of the
earlier steps.

## M0: repository and solution skeleton
- [x] Repository, README, `.gitignore`, legal rules, stack and architecture notes.
- [x] `BatTools.sln` with the projects from [architecture.md](architecture.md) (`net10.0`, Avalonia 12, xunit).
- [ ] CI build (build + synthetic tests only).
- [ ] `CLAUDE.md` kept up to date as the working context.

## M1: read the disc, browse archives (`BatTools.Formats`, `BatTools.Cli`)
- [x] `IGameFiles`: BIN/CUE reader (Mode 2 Form 1 sectors, ISO9660). Form 2 (XA / STR) sectors are read as 2048 bytes for now.
- [ ] `IGameFiles`: extracted directory; raw sector access for XA / STR.
- [x] MCD directory, IFF chunk walker.
- [x] LZNP unpacker (`LznpDecoder`; check against the user's disc still to do with the opt-in disc tests).
- [ ] CLI: `list`, `extract` (to a user-chosen folder), `scan` (the checks of `tools/scan_formats.py` in the research repo).
- [ ] Opt-in disc tests; synthetic fixtures for the unit tests.
- [x] App: menu (File: Open BIN/CUE, Close, Exit; About), file tree (disc folders -> MCD sub files -> FORM chunks), hex view as
  the fallback viewer.
- [ ] App: structure view.

## M2: pictures and text
- [ ] Texture pages: `B`/`T`/`C`, 4 and 8 bit with palettes, VRAM-style page view, PNG export.
- [x] LZNP pictures (loading screens, language banners, `WARN` / `SOON` TIMs): Pictures group in the Assets tab, picture viewer.
- [ ] `ZOOM` and `GFXC` Batcomputer pictures; PNG export.
- [ ] Localised text tables.

## M3: sound
- [ ] SPU ADPCM decoder, `SFX0` bank browser with playback and WAV export (envelope fields shown, not baked in).

## M4: 3D viewer
- [x] OpenGL renderer for the model and map viewers (`ModelGlRenderer`, `ModelSceneBuilder`, `ModelCamera`, `SpriteAtlas`; GL 3.3 core
  and ES 3.0): same look as the software rasteriser (flat light, nearest sprite texels from one atlas, vertex colours, outlines, bones),
  turning and zooming change uniforms only. The software rasteriser stays as the reference and the fallback (View menu > OpenGL).
- [x] Fly camera in the GL views (`FlyCamera`, perspective): WASD / arrows, Q / E, Shift, mouse look, wheel dolly; speed scales with the
  scene. The orbit zoom of the GL views has no practical limit (0.001 .. 100000).
- [x] View menu with the display switches shared by all 3D viewers (OpenGL, fly camera - on by default, solid, edges, textures, cull back faces,
  show undrawn): set once, they apply to every model and map viewer (`ViewOptions`).
- [x] Whole-district 3D view (Assets > World grids > CMAP, tab "3D city"; `CityModel`, `CityViewerViewModel`, `CityScene`,
  `ModelGlRenderer.RenderCity`): every piece of the grid at its cell, one mesh per distinct piece drawn at several offsets, one atlas for
  all tile pages of the district, meshes built by worker threads nearest first, only the pieces within a draw radius of the camera
  (slider) are drawn; GL only. Opens the exterior days `E1` / `E2` / `E3` (day = archive that holds the `CMAP`) and the interiors that
  have their own `*_CHUNK.MCD`. Not yet: light colours / tint, semi-transparency, texture animation, markers for the records of the pieces,
  start position from the level descriptor, frustum culling per piece, releasing the CPU copy of an uploaded mesh.
- [x] Software rasteriser: edge-function fill, parallel bands, reused buffers, frames drawn on a worker thread (newest request wins).
- [ ] Render backend interface and PS1 shader switches (affine mapping, vertex snapping, 15 bit colour, fog, semi-transparency, CLUT in the shader).
- [x] Model viewer, geometry: `ModelForm` / `ModelMesh` reader, `ModelRasterizer` (software, orthographic, flat shading, wireframe), Models group in the Assets tab.
- [x] Model viewer, textures: sprite table of the set (`ModelUv`), 4 / 8 bpp palettes, uv corners from the render command table of the EXE (`ExeInfo`).
- [ ] Model viewer: sets from other archives, `w` models, Gouraud colour records, semi-transparency.
- [x] Skeleton, animation tracks, skin weights: pose of one key, bones and weights in the model viewer.
- [x] Animation player: blend between keys, playback with loop and speed, key events listed, root motion switch.
- [x] glTF export (`.glb`: atlas, skin, animations); textures for sets found elsewhere on the disc (clue models).
- [ ] Transitions between animations, actor matrix, `w` models (district tile pages), Gouraud colours, semi-transparency.

## M5: maps and levels
- [ ] World grid view (`CMAP` with minimap symbols and `TINT` colours), map pieces, tile pages; level descriptor panel (fog,
  start position, music, background layer flags, texture records).
- [x] Map piece geometry viewer (Assets > Map pieces, tab 3D): vertices and render commands of every `MAP0` of the interiors (`I?_CHUNK.MCD`)
  and the exterior (`E?_CHUNK.MCD`), textured from the tile pages; height clip for ceilings and roofs.
- [ ] Whole district view: place the pieces by the `CMAP` world grid (interiors and exteriors), light colours and `TINT`.
- [ ] Cell overlay: camera mode, zone, collision kind, floor / ceiling heights, script trigger zone.
- [ ] Markers for enemies, pickups, 3D objects, lights, lifts, path nodes and fixed camera views; camera fly-through.
- [x] Map script disassembler (`MapScriptDisassembler`, `MapPiece.ScriptTable`; Assets > Map pieces, tab Scripts): the debug texts of the game with
  the arguments filled in, compare operators, loop nesting, `goto line` targets marked; the opt-in disc test walks all 683 script sections to the
  light records. Not yet: cross references between scripts (`Start event`), the texture animation loops as `Anim(n)`, script editing.
- [x] Enemy type (`NMES`) table view.
- [ ] Texture animation and light records.

## M6: smaller viewers
- [ ] Demo player (pad bit display), save slot inspector, memory card checksum validator.

## M7: editing
Order by risk, easiest first. Every step needs the read -> write byte-identical test for its format first.
- [ ] Text tables, level descriptor fields, save slots (sizes stay fixed; checksums recomputed).
- [ ] Palette and texture edits (same size).
- [ ] Change set, undo / redo, "save as new directory".
- [ ] Rebuilding MCD archives and BIN/CUE output with EDC/ECC (no EXE patch: the game finds files by name, see
  [formats.md](formats.md)).
- [ ] LZNP packer.
- [ ] Map record and script edits (same size first), then same-size model and map geometry edits (vertices, uv refs, handlers).

## Standing tasks
- Feed discoveries back to `bat_credit_card_decomp/docs/file_formats/`.
- Keep packaging cross-platform (Windows, Linux, macOS); do not add Windows-only dependencies to `Formats`, `Rendering` or `App`.
