# Architecture

## Solution layout (planned)

```
bat_credit_card_tools/
├── BatTools.sln
├── src/
│   ├── BatTools.Formats/      # pure library: no UI, no GL, no file dialogs
│   ├── BatTools.Rendering/    # renderer interface, GL backend, software backend, PS1 shader code
│   ├── BatTools.Audio/        # SPU ADPCM decoder, WAV writer (decoder is pure, playback is separate)
│   ├── BatTools.App/          # Avalonia application (views, view models)
│   └── BatTools.Cli/          # command line: list, extract, convert, validate
├── tests/
│   └── BatTools.Formats.Tests/   # synthetic fixtures + opt-in tests against the user's own disc
└── docs/
```

Dependency direction: `App -> Rendering, Audio, Formats`; `Cli -> Formats, Audio`; `Rendering -> Formats` (only for plain data
types such as `Mesh`, `Texture`); `Formats` depends on nothing but the BCL.

## Formats layer
Every format has three parts:
1. **Reader:** bytes -> a model object. Reports problems with an exception that names the file, the offset and what was
   expected (formats still have unknown fields, so readers must tolerate them).
2. **Model:** plain classes with the fields named as in `bat_credit_card_decomp/docs/file_formats/`. Unknown fields are kept
   (raw copies) so that a file can be written back unchanged.
3. **Writer:** model -> bytes, added when editing is supported for that format.

Round trip is the central test: `read -> write` must give identical bytes for every file of the user's disc (opt-in test).
Only after that does editing of the format start.

Container stack (outer to inner), matching the format docs:
```
disc image / extracted folder  ->  MCD archive (hash directory)  ->  sub file: FORM (IFF) | LZNP | text | raw
FORM chunks: MODL (M/O/S/W/N), _GFX (B/T/C), 0000 (MAP0 | MTP/MCL/MBX), SFX0 (X<nnn>), LEVL (LD<nn>), GFXC, ZOOM
raw sub files: CMAP (world grid, sometimes LZNP), TINT, NMES (enemy types), text <LANG><n>
raw disc files: MISC/DEMOn.BIN, SECT0/LEVDATA.BND (a FORM), STR / XA streams
```
A virtual file system interface (`IGameFiles`) hides where bytes come from: an extracted directory, a BIN/CUE image
(Mode 2 sectors, ISO9660 read by our own small reader), or an in-memory fixture used by tests. Edits are layered on top
(see below).

## Rendering layer
```
IRenderBackend { Upload(Mesh), Upload(Texture, Palette), Draw(Scene, Camera, RenderSettings) }
```
- `RenderSettings` carries the PS1 switches: affine mapping on/off, vertex snapping on/off, nearest/linear, 15 bit colour, fog
  (near/far from the level descriptor), semi-transparency modes.
- Backends: OpenGL (3.3 core, inside an Avalonia `OpenGlControlBase`) and a software rasteriser (derived from `PSXRenderer`).
- In the app the model and map viewers draw through `ModelScene`: `ModelSceneBuilder` turns a mesh (or a map piece), a pose and the
  display settings into triangle, outline and bone arrays (model units, unindexed triangles that carry sprite rectangle, uv and colour),
  `SpriteAtlas` packs all sprites of a texture set into one RGBA texture, `ModelCamera` holds the viewpoint (same placement as the software
  `ModelRasterizer`; it yields the clip matrix and the rotation for the shader) and `ModelGlRenderer` draws it. A scene depends on the pose
  and settings only, never on the viewpoint, so orbiting costs no buffer upload. Backface culling, the light level and the outline culling
  are done in the shaders from the screen-space orientation of each face.
- A whole district is a `CityScene`: a list of `CityInstance` (a shared `CityPiece` mesh plus the world offset of its cell) and one atlas.
  `ModelGlRenderer.RenderCity` keeps one vertex buffer per distinct mesh and draws it once per instance with the offset as a uniform
  (`uOffset`), uploading a few meshes per frame. The app side (`CityModel`: grid, chunk archives, tile pages; `CityViewerViewModel`: draw
  radius, worker threads) lives in `BatTools.App`; world coordinates are rebased on a piece near the middle so the floats stay small.
- Scene content is built by small adapters from format models: `ModelScene` (mesh + skeleton + animation + skin weights),
  `MapScene` (world grid cells + map objects + enemy / light / lift markers), `TexturePageScene` (VRAM view).
- Coordinates and units follow the game: 12 bit angles (4096 = full turn), 1/4096 fixed point, map cells of 512 units. The
  conversion to float happens only in the scene adapters.

## Application layer
- A *workspace* is the opened disc / folder with a tree of files. Each opened file becomes a *document* with its own view model
  and a viewer or editor chosen by file type.
- Viewers planned: archive browser (hex + structure tree), texture page / palette, model viewer (skeleton, animation player),
  map viewer (with cell, record and camera overlays), map script disassembly, enemy type table, Batcomputer pictures, sound
  bank player, text table, level descriptor form, demo player, save slot inspector.
- Every structure view has a "raw bytes" tab, so unknown fields can be inspected while the format docs are incomplete.
- Findings flow back: when a viewer shows something unexplained, the structure tab makes it easy to note the offset for
  `bat_credit_card_decomp/docs/file_formats/`.

## Editing model (later milestones)
- The source is **read only**. Changes live in a *change set* (replaced sub files plus patched bytes).
- "Save" writes a **new** output: a directory of modified files, or a rebuilt BIN/CUE where the changed MCD archives are
  re-laid out. A rebuild must keep the CD file system consistent (ISO9660 directories and path table, EDC/ECC for Mode 2
  Form 1 sectors, XA / STR interleaving). The EXE needs no patch: its asset table holds only names, the game looks every file
  up with `CdSearchFile` at run time.
- MCD directory entries are `{u16 sectors, u16 start, name}`: replacing a sub file with a bigger one means re-packing the archive
  (new directory, sector numbers relative to the archive). This is the main risk of the editor and the reason a `validate`
  command (re-read and compare) exists.
- Undo / redo works on the change set.
- LZNP: the unpacker is known; a packer does not exist and must be written. Its output has to be accepted by the game's
  unpacker, not necessarily be byte-equal to the original.

## Testing
- Unit tests use synthetic data only.
- Opt-in disc tests (`BAT_DISC_DIR`): scan all MCDs and FORMs, check that chunk chains end where the format docs say, round trip.
- Golden checks of derived numbers against facts stated in the format docs (e.g. 148 `W` chunks whose vertex runs partition the
  model, 1769 `N` chunks whose track chains end at the chunk end).
