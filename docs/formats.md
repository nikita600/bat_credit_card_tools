# Formats: readiness and sync with the research repository

The source of truth for every format is `bat_credit_card_decomp/docs/file_formats/` (sibling repository). This repository
implements those documents and must not become a second, diverging description. When the implementation finds that a
document is wrong or incomplete, fix the document there (and note it in the commit).

Evidence tags used there: **[code]** read from the ported game code, **[disc]** checked by scanning the NTSC-U disc,
**[notes]** from older notes, **[guess]** inferred. A reader should treat **[guess]** fields as raw data until checked.

## Readiness for implementation (state 2026-11-17)

Synced with the research repository after commit `037139b` plus the format work of 2026-11-17 (primitive records, asset table,
clue records, `VCFG`, text characters, loading screens, coarse grid; not yet committed there at the time of writing). Every sub
file and every disc file now has a documented layout; the research README lists what is left (bytes without a reader, values
copied but not traced to a meaning, names).

| Format | Document there | Viewer possible | Editing possible | Gaps that matter |
|--------|----------------|-----------------|------------------|------------------|
| CD image, ISO9660 | (standard) | yes | needs EDC/ECC writer | none in the format; Mode 2 handling is ours to write |
| Asset table (EXE) | `executables_and_saves.md` | yes | not needed | 131 entries at 0x80061CB0; size / CD position are 0 in the EXE and filled at run time by `CdSearchFile`, so a rebuilt disc needs no EXE patch |
| MCD archive | `mcd_archive.md` | yes | yes (repack) | hash-table directory (`Mcd_NameToIdx`, 0x21 probes) must be rebuilt on write; complete list of sub-file names there |
| IFF `FORM` container | `iff_container.md` | yes | yes | none |
| LZNP compression | `lznp.md` | yes | needs a packer | packer does not exist; `ZOOM`/`GFXC` chunks are headerless LZNP streams. Content known: loading screens 640 x 240, language banners 640 x 100, `WARN` / `SOON` are TIM files |
| Texture pages `_GFX` (`B`/`T`/`C`) | `textures.md` | **done** (viewer, disc test reads all 36 forms) | yes | none: page height (128/224/256 rows from the `T` size), the zero padding of `B` chunks and the ignored palette byte of 8 bpp sprites are now in `textures.md` |
| Batcomputer pictures (`ZOOM`, `GFXC`) | `batcomputer_pictures.md` | **done** (viewers, Assets > Maps and Photos; found by the form subtype) | yes | none; photo n belongs to map n (confirmed by the clue records) |
| Clue / event records `CLU1..3` | `clue_records.md` | **done** (viewer, Assets > Clues; found by sub file name) | yes | 20-byte tagged records (events, groups, positions); position fields not traced |
| Vehicle table `VCFG` | `misc_forms_and_raw.md` | **done** (viewer, Assets > Vehicles; found by sub file name, no magic) | yes | 20 x 32 bytes; model and speeds known, other fields are plain copies into the vehicle object |
| Models `M`/`O` | `models.md` | geometry and textures **done** (viewer, Assets > Models; software render, `MODL` forms read by the disc test: 74 forms, 1135 meshes). Textures: the uv index is the running number of the sprite records over all `B` chunks of the set in chunk order (exact on the district archives: record count = largest uv index + 1); the set's pages are the `_GFX` forms of the **same MCD**, preferring the paired sub file name (`MODL`/`TPGE`, `GR3M`/`GR3T`: a **[guess]** from the names). Uv corners and the mirror / rotation flags follow `RenderPolys` and `func_800207D0`; the flags come from the render command table read from the user's EXE (`ExeInfo`). CLUT rule (`Texture_CLUT_Handler`): colour index 0 is transparent, every other colour is opaque and black becomes `0x0421`. Not yet: sets whose pages live in another archive (`c` of `CLUE.MCD`, `e` of `PIKM`), `w` models (no set), colour index records / Gouraud, semi-transparency, texture animation records | same size (vertices, uv refs, handlers) | primitive records are documented ("Primitive records" in `models.md`: 4 vertex indices, uv ref, colour index + last bit, handler number into the EXE command table at 0x800226E8). uv refs index the sprite records built from the `B` chunks of the model's texture set (M+0x04). The handler table is EXE data: read it through `ExeInfo`, do not hard-code it. Bounds = size + `(-max x, max y, -max z)`; the trailing array is `n` u16 attachment vertices. Left: entry flags from bits 12-14 of the vertex count |
| Skeleton `S`, animation `N`, skin `W` | `models.md` | **done** (viewer, Assets > Models: pose of one animation key, bones over the model, skin weights as colours) | partly | `FixedMatrix` / `SkeletonPose` repeat the integer matrix code of `func_80029ABC` (commands 0-10) and the skinning of `func_80022500`; the disc test poses all 148 skeletons with every fitting animation (first and last key). Facts found while reading the disc (not yet in `models.md`): `S`, `W` and `N` come with the **`O<nnn>`** chunks (characters), not `M`; the `parent` field of bone `i` is `parent bone - 1` (the game reads `bones[stored + 1]`, so -1 = the root); the bytes behind the bone records are the bone names (`lhipjoint`, `lfemur`, ... `rfingers`, zero-terminated, one per bone 1..count); skin record `k` uses the matrix of bone `k + 1`, and an empty record has `count 0, first 0xFFFF`; 10 of the 1769 `N` chunks (5 two-frame ones in `IC`/`IP`/`E?` archives, 2 `N117` in `ID`/`IM`, ...) have extra bytes before the first track, so the stride walk cannot read them (kept as raw, shown as unusable). The sine table is read from the EXE (`D_80062C50`); a computed one differs in 41 of 4096 entries. Animation player **done**: a frame is posed from the last key at or before it and blended with the next key by `(4096 / (r4 - r3 + 1)) * (frame - r3)` (`func_8002880C`, `func_800282F0`); on the disc the first key is at frame 0 and the last at `frames` in all 1747 keyed animations; time runs at `speed / 256` frames per second (the game adds `speed / 20` per tick; 7680 = 30 frames/s, the tick of 1/20 s is inferred from the divisor); key events are shown as described in `models.md` (not executed); the X / Z translation can be dropped like the game does in its ground-motion mode. Not yet: transitions between two animations (`+0x11C0`), the actor matrix (the game scales a pose by 1/16, so its GTE blend stays inside 16 bits; the viewer blends exactly), `M` models of the player and bike have no skeleton |
| Maps `MAP0` | `maps_and_levels.md`, `map_records.md`, `map_scripts.md` | header counts, texture keys and the cell table **done** (viewer, Assets > Map pieces); geometry and record tables not yet | yes for record fields and same-size geometry | primitives are lists of render commands (bit 7 ends a list, coarse grid points to list starts, last record is a never-drawn terminator); coarse grid word = visibility walls + list start. All header tables H+0x04..0x44 are decoded (camera views, enemies, pickups, 3D objects, lifts, interaction classes, scripts, lights, texture animations, colour index records); table sizes checked on all 683 maps. Left: cell byte 6 (no reader), meaning of most cell kind values, enemy bytes 0x0E/0x0F, pickup byte 8 |
| Map scripts | `map_scripts.md` | yes (disassembly, 130 opcodes 0x00-0x81) | yes (same length) | none for the layout |
| Enemy types `NMES` | `map_records.md` | **done** (viewer, Assets > Enemy types; found by sub file name) | yes | raw file in `INGAME.MCD`, 48 x 210 bytes; tint bytes are a **[guess]** |
| World grid `CMAP`, `TINT` | `world_grid.md` | **done**: `CMAP` (Assets > World grids, also the LZNP copy) and `TINT` (Assets > Tint tables); both found by sub file name | yes | names of the 16 colours only; last cell is the `FOOT` marker |
| Level descriptor `LEVDATA.BND` | `level_data.md` | **done** (viewer, Assets > Levels; found by the `LEVL` subtype) | yes | none (u16 at +0x3C is the tile page context count, not read by the code) |
| Sound banks `SFX0` | `text_and_sound.md` | entry table **done** (viewer, Assets > Sound banks); playback needs an SPU ADPCM decoder, standard | yes | none for the entries |
| Music / XA / STR | `misc_forms_and_raw.md` (standard PS1 formats) | via standard decoders | no | XA files interleave 16 (`XA00/01`) or 8 (`XACDDA`, `XAEXT1/2`) channels; read raw 2336-byte sectors from the image |
| Localised text | `text_and_sound.md` | **done** as raw glyph bytes (viewer, Assets > Text; ASCII shown, other bytes as `<XX>`) | yes | bytes are glyph numbers of font set `f` (no encoding table); control codes `\n`, tab, `|0..3`, `|<button>` documented. Showing them as Unicode needs a hand-made glyph map |
| DEMO | `misc_forms_and_raw.md` | **done** (viewer, Assets > Demos; found by file name) | yes | none (demo scene table lives in the EXE) |
| Memory card save, save slot | `memory_card.md`, `save_slot.md` | yes | yes (checksums known) | names of abilities and gadgets; `Var` indices used only by map scripts have no fixed meaning; option byte 0x12DF is the brightness |

## Rules for implementers
1. Read by the document; keep every field, also the unknown ones, so that a write gives the same bytes.
2. A format is "done" when the opt-in disc test reads **every** file of that kind on the user's disc and the chunk chains
   end where the document says (the documents list such checks, e.g. counts of chunks).
3. Do not hard-code offsets of the EXE (asset table, overlay table) in the formats library. They belong to a small
   `ExeInfo` class that reads them from the user's own `SLUS_003.93` and fails with a clear message on another version.
4. Region: the documents were checked on the NTSC-U disc (`SLUS_003.93`). Other regions are not covered; detect and refuse
   rather than guess.

## Open research
Nothing blocks a viewer or a same-size editor any more. Before a disc rebuild, check the limits of the libcd `CdSearchFile` of
this build (number and size of directories) against the planned layout. Everything else (bytes without a reader, values not
traced to a meaning, names) is listed under "Open items" in the research README and is shown as raw bytes.
