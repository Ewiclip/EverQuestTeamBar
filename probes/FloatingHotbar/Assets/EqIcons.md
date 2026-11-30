# Bundled EverQuest icons

`EqIcons.zip` contains the item and spell artwork used by Team Bar when an EverQuest installation is unavailable. The atlas pixels are copied unchanged from a local EverQuest Live installation. EverQuest artwork remains attributable to Daybreak Game Company; the archive is separate from Team Bar's application branding.

Regenerate it with Python on Windows:

```powershell
python tools/build-eq-icon-pack.py --game-directory <Live-folder> --output probes/FloatingHotbar/Assets/EqIcons.zip --replace
```

The generator validates the Live launcher identity, the atlas formats and dimensions, and the spell-file column layout. It copies only the textures referenced by `A_DragItem` and `A_SpellIcons`, preserving their original XML frame order, grid direction, and saved `eq:item:<id>` / `eq:spell:<id>` keys. It removes unrelated XML declarations and animations, including spell gems. Spell-name search uses a derived icon/name index rather than the complete spell-data file.

The archive stores the two minimal animation manifests, unchanged DDS/TGA sheets, `spell-names.tsv`, and `manifest.json`. The manifest records schema version 1, counts, source-file hashes, and archive-entry hashes. It contains no account data, executable, configuration files, or absolute installation path. Fixed ZIP timestamps and sorted entries make identical input snapshots reproducible. Output replacement requires `--replace` and occurs only after the new archive passes a byte-for-byte verification.
