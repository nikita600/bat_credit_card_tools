# Hard rules (legal hygiene)

Never break these:
1. **Never commit:** disc images, the original EXE and overlays, MCD/BND/STR/XA files, memory card dumps, extracted or exported
   assets (PNG, WAV, glTF, JSON made from game data), PsyQ/SDK files.
2. All of the above is in `.gitignore`. Before every commit check `git status` for anything that should not be there.
3. **No screenshots of the application showing original assets** in the README or the docs. Describe the UI in words, or use
   mock data that is clearly made up (generated test patterns, procedural models).
4. **Test data is synthetic.** Unit tests build their own tiny archives, textures and models in code. Tests that need the real
   disc are opt-in (they read a path from an environment variable such as `BAT_DISC_DIR` and are skipped when it is not set)
   and never copy anything into the repository.
5. Keep the disclaimer from the README in the README and in the repository description.
6. Do not use leaked original source code or tools, and do not copy from them.
7. The application must not upload, bundle or cache game data outside the user's machine. Caches (thumbnails, decoded
   textures) live in the user's local app-data folder, not next to the binaries.
8. Editing never modifies the source in place: output goes to a new file or image (see [architecture.md](architecture.md)).
9. Format knowledge (offsets, fields, algorithms) comes from `bat_credit_card_decomp/docs/file_formats/` and may be written
   down here; game data itself may not.
