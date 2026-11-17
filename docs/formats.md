# Formats: readiness and sync with the research repository

The source of truth for every format is `bat_credit_card_decomp/docs/file_formats/` (sibling repository). This repository
implements those documents and must not become a second, diverging description. When the implementation finds that a
document is wrong or incomplete, fix the document there (and note it in the commit).

Evidence tags used there: **[code]** read from the ported game code, **[disc]** checked by scanning the NTSC-U disc,
**[notes]** from older notes, **[guess]** inferred. A reader should treat **[guess]** fields as raw data until checked.

## Readiness for implementation (state 2026-11-17)

| Format | Document there | Viewer possible | Editing possible | Gaps that matter |
|--------|----------------|-----------------|------------------|------------------|
| CD image, ISO9660 | (standard) | yes | needs EDC/ECC writer | none in the format; Mode 2 handling is ours to write |
| MCD archive | `mcd_archive.md` | yes | yes (repack) | asset table in the EXE holds sizes/positions, see below |
| IFF `FORM` container | `iff_container.md` | yes | yes | none |
| LZNP compression | `lznp.md` | yes | needs a packer | packer does not exist |
| Texture pages `_GFX` (`B`/`T`/`C`) | `textures.md` | yes | yes | none known |
| Batcomputer pictures (`ZOOM`, `GFXC`) | `batcomputer_pictures.md` | yes | yes | none known |
| Models `M`/`O` | `models.md` | geometry yes; textured needs the primitive record layout | no | the 12-byte primitive records are only called "polygons" there; their fields (type, vertex indices, UV, CLUT) must be written down first (**not verified at the time of writing**, check `models.md` and the draw code `text_a1.c`) |
| Skeleton `S`, animation `N`, skin `W` | `models.md` | yes | partly | bone command semantics 0-10 are only summarised; tracks beyond the skeleton's commands are unexplained |
| Maps `MAP0`, world grid `CMAP`/`TINT` | `maps_and_levels.md`, `map_records.md`, `world_grid.md` | yes | partly | several tables at H+0x20..0x44, bytes 6/7 of the cell, some enemy / 3D object fields are unknown |
| Level descriptor `LEVDATA.BND` | `level_data.md` | yes | yes | u16 at +0x3C |
| Sound banks `SFX0` | `text_and_sound.md` | yes (needs an SPU ADPCM decoder, standard) | yes | none for the entries |
| Music / XA / STR | standard PS1 formats | via standard decoders | no | music scripts are code-driven, not documented as a file format |
| Localised text | `text_and_sound.md` | yes | yes | none |
| DEMO | `misc_forms_and_raw.md` | yes | yes | none |
| Memory card save, save slot | `memory_card.md`, `save_slot.md` | yes | yes (checksums known) | meaning of most `Var` indices and character bytes |

## Rules for implementers
1. Read by the document; keep every field, also the unknown ones, so that a write gives the same bytes.
2. A format is "done" when the opt-in disc test reads **every** file of that kind on the user's disc and the chunk chains
   end where the document says (the documents list such checks, e.g. counts of chunks).
3. Do not hard-code offsets of the EXE (asset table, overlay table) in the formats library. They belong to a small
   `ExeInfo` class that reads them from the user's own `SLUS_003.93` and fails with a clear message on another version.
4. Region: the documents were checked on the NTSC-U disc (`SLUS_003.93`). Other regions are not covered; detect and refuse
   rather than guess.

## Open research that blocks tools
- Primitive record layout of models (textured model view).
- `MAP0` unknown tables (full map editing).
- How the game locates a sub file on the disc when the archives are re-laid out (EXE asset table: `AssetEntry` has the file
  name, size, buffer and 4 CD position bytes); needed before any disc rebuild.
