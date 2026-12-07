# Changelog

## 1.1.0 (2026-12-07)
- New: Bundle Cache. Large LZMA-compressed asset bundles that mods load from their DLL are converted to LZ4 once, in the background, and loaded from that copy on later starts. The first start after the update loads them as before.
- The copies are in `BepInEx/cache/StartupBoost/bundles` (the folder can be changed in the config). They are larger than the originals: 1205 MB for 881 MB of LZMA bundles in our modpack.
- The cache cleans up at game start: leftovers of an interrupted conversion, copies not loaded for more than 14 days, and above 4096 MB the copies unused for the longest time. Nothing is converted if that would leave too little free space on the drive.
- A changed bundle (mod update, new Unity version of the game) gets a new copy. Load calls with a CRC value, async load calls, bundles under 1 MB and bundles that are not LZMA are left alone.
- Switch it off with `Enabled = false` in the new config section `3 - Bundle Cache`; the cache folder can then be deleted. Not tested on Linux and not tested switched on on a dedicated server; see the README.
- New log lines with the load and conversion times of the bundles.
- The plugin's own config entries are written in one go.
- Config Batch and Type Name Cache are unchanged.
- The package now contains `NOTICE.txt` (credit for ideas from ValPerfPatcher, MIT licence).

## 1.0.0 (2026-12-05)
- First version: Config Batch and Type Name Cache.
