# Formats: readiness and sync with the research repository

The source of truth for every format is `bat_credit_card_decomp/docs/file_formats/` (sibling repository). This repository
implements those documents and must not become a second, diverging description. When the implementation finds that a
document is wrong or incomplete, fix the document there (and note it in the commit).

Evidence tags used there: **[code]** read from the ported game code, **[disc]** checked by scanning the NTSC-U disc,
**[notes]** from older notes, **[guess]** inferred. A reader should treat **[guess]** fields as raw data until checked.

## Readiness for implementation (state 2026-11-17)

Synced with the research repository at commit `037139b` ("Decode the remaining map tables, scripts and save fields"). Its
README now states that everything the game code reads is decoded; what is left are bytes without any reader in the EXE or
the overlays, and names.

| Format | Document there | Viewer possible | Editing possible | Gaps that matter |
|--------|----------------|-----------------|------------------|------------------|
| CD image, ISO9660 | (standard) | yes | needs EDC/ECC writer | none in the format; Mode 2 handling is ours to write |
| MCD archive | `mcd_archive.md` | yes | yes (repack) | hash-table directory (`Mcd_NameToIdx`, 0x21 probes) must be rebuilt on write; asset table in the EXE, see below |
| IFF `FORM` container | `iff_container.md` | yes | yes | none |
| LZNP compression | `lznp.md` | yes | needs a packer | packer does not exist; `ZOOM`/`GFXC` chunks are headerless LZNP streams |
| Texture pages `_GFX` (`B`/`T`/`C`) | `textures.md` | yes | yes | none known |
| Batcomputer pictures (`ZOOM`, `GFXC`) | `batcomputer_pictures.md` | yes | yes | `GFXC` chunk n <-> `ZOOM` form n pairing is **[guess]** (counts match) |
| Models `M`/`O` | `models.md` | yes, textured | same size (vertices, uv refs, handlers) | primitive records are documented ("Primitive records" in `models.md`: 4 vertex indices, uv ref, colour index + last bit, handler number into the EXE command table at 0x800226E8). Model uv table = sprite records of the texture set is a **[guess]**. The handler table is EXE data: read it through `ExeInfo`, do not hard-code it |
| Skeleton `S`, animation `N`, skin `W` | `models.md` | yes | partly | resolved: track count equals what the skeleton commands consume (commands 7-10 take three tracks, all chains checked), key/event bytes, motion halfwords, skin records fully checked. Left: speed field is a **[guess]** (frames per second) |
| Maps `MAP0` | `maps_and_levels.md`, `map_records.md`, `map_scripts.md` | yes | yes for record fields and same-size geometry | primitives are lists of render commands (bit 7 ends a list, coarse grid points to list starts, last record is a never-drawn terminator). All header tables H+0x04..0x44 are decoded (camera views, enemies, pickups, 3D objects, lifts, interaction classes, scripts, lights, texture animations, colour index records); table sizes checked on all 683 maps. Left: cell byte 6 (no reader), meaning of most cell kind values, enemy bytes 0x0E/0x0F, pickup byte 8 |
| Map scripts | `map_scripts.md` | yes (disassembly, 130 opcodes 0x00-0x81) | yes (same length) | none for the layout |
| Enemy types `NMES` | `map_records.md` | yes | yes | raw file in `INGAME.MCD`, 48 x 210 bytes; tint bytes are a **[guess]** |
| World grid `CMAP`, `TINT` | `world_grid.md` | yes | yes | names of the 16 colours only; last cell is the `FOOT` marker |
| Level descriptor `LEVDATA.BND` | `level_data.md` | yes | yes | none (u16 at +0x3C is the tile page context count, not read by the code) |
| Sound banks `SFX0` | `text_and_sound.md` | yes (needs an SPU ADPCM decoder, standard) | yes | none for the entries |
| Music / XA / STR | standard PS1 formats | via standard decoders | no | music scripts are code-driven, not documented as a file format |
| Localised text | `text_and_sound.md` | yes | yes | none |
| DEMO | `misc_forms_and_raw.md` | yes | yes | none (demo scene table lives in the EXE) |
| Memory card save, save slot | `memory_card.md`, `save_slot.md` | yes | yes (checksums known) | names of abilities and gadgets; `Var` indices used only by map scripts have no fixed meaning |

## Rules for implementers
1. Read by the document; keep every field, also the unknown ones, so that a write gives the same bytes.
2. A format is "done" when the opt-in disc test reads **every** file of that kind on the user's disc and the chunk chains
   end where the document says (the documents list such checks, e.g. counts of chunks).
3. Do not hard-code offsets of the EXE (asset table, overlay table) in the formats library. They belong to a small
   `ExeInfo` class that reads them from the user's own `SLUS_003.93` and fails with a clear message on another version.
4. Region: the documents were checked on the NTSC-U disc (`SLUS_003.93`). Other regions are not covered; detect and refuse
   rather than guess.

## Open research that blocks tools
- How the game locates a sub file on the disc when the archives are re-laid out (EXE asset table at 0x80061CB0, indexed by the
  file ids of `LEVDATA.BND`; `AssetEntry` has the file name, size, buffer and 4 CD position bytes); needed before any disc
  rebuild.
- Not blocking, shown as raw bytes: `MAP0` cell byte 6, cell kind meanings beyond the collision shapes, enemy bytes 0x0E/0x0F,
  pickup byte 8 (all without a reader in the game code); coarse grid word bits 0-3 and 17-31 (not described yet).
