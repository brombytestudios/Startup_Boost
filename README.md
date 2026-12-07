![Startup Boost](https://cdn.hexium.gg/upload/3548/images/bd560738bb269bf2c866db87.png)

# Startup Boost

> **Unofficial add-on** by Valheim_Senfdeckel. It is not made, supported or endorsed by the authors of BepInEx or HarmonyX, or of the mods whose startup it speeds up.

Shortens the start of a Valheim client or server that runs many mods, without changing any setting value or game behaviour. It removes three startup costs: BepInEx rewrites a config file on every single setting that a mod registers, HarmonyX searches all loaded types on every type-name lookup, and Unity unpacks every LZMA-compressed asset bundle of a mod in full on every start.

## What it does

**Config Batch**

- While the mods load, every config save is held back. When BepInEx reports that all plugins are loaded, each affected file is written once.
- What is written is always the current state in memory. Values, defaults, orphaned entries and config sync are unchanged; only the time of writing changes.
- A file is only written if its content would differ from what is on disk, so file watchers of other mods see no write for unchanged files.
- If a mod reloads or opens a config file during startup, the held state of that file is written first, so the mod sees the same state as without this plugin.
- After startup every save goes through immediately again; changing settings in game works as usual.

**Type Name Cache**

- HarmonyX's `AccessTools.TypeByName` searches the types of all assemblies on every call. This plugin answers the lookup from a dictionary instead, in the same order as the original (checked against HarmonyX 2.9).
- Anything the dictionary cannot answer safely goes to the original method.

**Bundle Cache** (new in 1.1.0)

- Many mods carry large LZMA-compressed asset bundles inside their DLL and load them with `AssetBundle.LoadFromStream` or `AssetBundle.LoadFromMemory`. Unity unpacks such a bundle completely on every start, on one core.
- The first time such a bundle is loaded, it loads the normal way. In the background the plugin lets Unity write an LZ4 copy of it (`AssetBundle.RecompressAssetBundleAsync`, low priority, two at a time by default).
- From the next start on, the copy is loaded with `AssetBundle.LoadFromFile` and the original load call is skipped. The assets and their names are the same; only the compression of the file differs.
- Only bundles that are LZMA-compressed and at least 1 MB in size are handled. Smaller bundles, bundles that are already LZ4 or uncompressed, load calls with a CRC value, the async load calls and `LoadFromFile` are left alone.
- If the game is closed before all copies are written, the missing ones are converted on the next start.

If a patch cannot be applied (for example with another BepInEx, HarmonyX or Unity version), the plugin logs a warning and that part stays off.

## Installation

Install with a mod manager (for example Gale), or put the DLL into `BepInEx/plugins/Valheim_Senfdeckel-Startup_Boost/`.

**Server and clients, each on its own.** It works on each side independently and does not need to be installed on both. Settings take effect from the next start. To remove it, delete the folder, and `BepInEx/cache/StartupBoost` if the Bundle Cache was on.

The plugin's GUID starts with `___`, so BepInEx loads it before all other plugins.

## Configuration

`BepInEx/config/___senfdeckel.startupboost.cfg` (the descriptions in the file are in German for now):

| Section | Setting | Default | Meaning |
|---|---|---|---|
| 1 - Config Batch | Enabled | true | Write config files once after game start instead of once per setting; values do not change |
| 2 - Type Name Cache | Enabled | true | Answer Harmony's type lookup from a dictionary; same result as the original |
| 3 - Bundle Cache | Enabled | true | Convert LZMA bundles of mods to LZ4 once and load the copies from the next start on. `false` switches the part off; the cache folder can then be deleted |
| 3 - Bundle Cache | Cache folder | (empty) | Folder for the LZ4 copies. Empty = `BepInEx/cache/StartupBoost/bundles` in the game folder |
| 3 - Bundle Cache | Minimum bundle size (KB) | 1024 | Smaller bundles are left alone (64 to 1048576) |
| 3 - Bundle Cache | Parallel conversions | 2 | How many bundles are converted at the same time in the background (1 to 8). More finishes sooner but needs more memory |
| 3 - Bundle Cache | Delete unused after (days) | 14 | Copies that were not loaded for this many days are deleted at game start. 0 = never |
| 3 - Bundle Cache | Maximum cache size (MB) | 4096 | Above this total, the copies unused for the longest time are deleted at game start. 0 = no limit |
| 3 - Bundle Cache | Keep free on drive (MB) | 2048 | Reserve of free space; if a conversion would cut into it, nothing is converted and the bundles load as before |

Temporary files for the comparison are written to `BepInEx/cache/StartupBoost` and removed again.

## Bundle Cache: disk space, safety, servers

**Where the copies are and how much space they need**

- The copies are in `BepInEx/cache/StartupBoost/bundles` in the game folder, as `<key>.lz4bundle` with a small `<key>.used` marker each. Another folder can be set in the config.
- LZ4 copies are larger than the LZMA originals. In our modpack 14 bundles with 881 MB became 1205 MB of copies, about 1.4 times the size. How much you need depends on your mods.
- On the first start the LZMA data of each bundle is also written there and removed when its copy is done. In our modpack that is up to 881 MB more for a short time.
- A bundle is only converted if the drive has at least three times its size plus the reserve from the config (default 2048 MB) free. Otherwise the plugin logs one warning and the bundles load as before.
- The cache cleans up at every game start: leftovers of an interrupted conversion, copies that were not loaded for more than 14 days (for example after a mod update) and, above 4096 MB in total, the copies unused for the longest time. Both limits are settings.

**What happens when a bundle changes**

- Each copy belongs to a key made from the bundle's length and a hash over the game's Unity version, the first 64 KB, eight samples of 32 KB and the last 256 KB of the bundle. An LZMA bundle is one compressed stream, so a change in its content also changes its end.
- After a mod update or a Unity update of the game the key is therefore a new one: the bundle loads the normal way once and gets a new copy. The old copy is removed by the cleanup.
- A finished copy is checked before it is put in place and again before its first use in a session: UnityFS header, size in the header equal to the file size, no LZMA block left. A copy that fails the check or cannot be loaded is deleted and the original bundle loads instead.
- Load calls that pass a CRC value are never answered from the cache, so a CRC check that a mod asks for still runs on the original data.
- Whenever something unexpected happens (the stream cannot be read or is not at its start, the header cannot be parsed, the conversion fails), the original load call runs as without this plugin.

**Dedicated servers**

- The Bundle Cache is on by default on every side. On our rented Linux server we switched it off: the server restarts rarely, and nothing about the cache is tested there (other operating system). Our players have it on.
- Switching it off makes sense on a server that restarts rarely, where disk space is tight, or as long as you have not checked a first and a second start yourself. Config Batch and Type Name Cache keep working without it.
- To have it off from the first start with 1.1.0, add this to `BepInEx/config/___senfdeckel.startupboost.cfg` before starting (the plugin fills in the other entries):

```
[3 - Bundle Cache]
Enabled = false
```

- To check it, read `BepInEx/LogOutput.log`. The log lines are in German for now. The start line ends with `Bundle Cache an` (on) or `Bundle Cache aus` (off). The cache's own lines start with `Buendel-Cache` and name each bundle loaded the normal way, each finished copy, and a summary with the times.

## Compatibility and status

- Requires BepInEx. No other dependencies; it does not need Path of Valheiman or Jötunn.
- 1.1.0 runs on our dedicated Linux server (bundle cache off there) and in our players' setup since 2026-12-07. Version 1.0.0 was in use on both since 2026-12-05.
- Bundle Cache, tested on 2026-12-07 in an automated test run on a local Windows test copy of the client (large modpack, 104 plugins, local world, no server running), from the plugin's own log lines:
  - First start with an empty cache: 14 LZMA bundles (881 MB) loaded the normal way in 35.5 s. The 14 LZ4 copies (1205 MB) were written in the background within 85 s. No warning from the cache, no leftover files.
  - Second start of the same copy: all 14 bundles came from the cache in 0.26 s, none was unpacked from LZMA. That is 35.2 s less bundle loading per start on that PC. No source in the log had more error lines than in the first start.
  - A later start with the cache had an idle main menu after 119.4 s (one run, with a measuring tool loaded). The test run had no start without Startup Boost, so there is no before and after for the whole start.
  - In the same test run the server operator went through a checklist by hand; one point was to look at an item or creature from each of ten mods whose bundles came from the cache (models, textures, icons). No problems were reported. That was one session.
- Test server in the same run (local Windows copy, 77 plugins) with the Bundle Cache switched off: the start line reports it as off, no cache folder was created, and the lobby was registered after 172 s, 156 s and 154 s in three starts. Loading all bundles took 42.2 s in one measured start of that server.
- All these times come from one PC. They show the difference within a run, not what you will see.
- Config Batch and Type Name Cache are unchanged since 1.0.0. Measured with 1.0.0 on local test copies with a large modpack (73 plugins on the server, 93 on the client), by comparing runs without and with the plugin:
  - Server, with four large configs deleted beforehand (like a first install): time spent on config saving 55.0 s to 0 s, type lookups 19.4 s to 1.5 s. With existing configs the saving is smaller.
  - Client: config saving 35.7 s to 0 s, type lookups 14.5 s to 2.6 s.
  - The config folders were the same afterwards: on the server 284 of 288 files byte-identical and the other four differ only in timestamps; on the client 295 of 299 byte-identical, the other four with equal keys and values.
- Offline test project with 135 checks for 1.1.0: same files and values with and without batching; unchanged files are not touched; type lookups equal to the original for 835 names; bundle headers and keys on synthetic files and on the 54 bundles inside the DLLs of our modpack (36 of them LZMA); cleanup rules, the check of a copy and the free-space rule; the five patched load calls with the real Harmony, including the CRC case and a conversion that cannot start.
- Not tested:
  - The Bundle Cache of 1.1.0 switched on on a dedicated server. Our test server and our live server only ran with it off. An earlier prototype of the cache did convert bundles on a local Windows dedicated server on 2026-12-05.
  - The Bundle Cache on Linux. It has never run there.
  - Memory use with and without the Bundle Cache.
  - Whether the first start with an empty cache takes longer than a start without the cache. The plugin writes the bundle data to disk while the mods load.
  - Closing the game during the conversion, in the game. Only the cleanup rules are covered by the offline test.
  - Other modpacks and other PCs than ours. How much time you save depends on your mods.

## Credits

- BepInEx: plugin framework and config system; its `ConfigFile` class is patched at runtime.
- HarmonyX: the patching library; its `AccessTools.TypeByName` is answered from a dictionary.
- [ValPerfPatcher](https://github.com/skatefast29/ValPerfPatcher) (MIT licence, Copyright (c) 2026 BarryWhite): three rules of the Bundle Cache were taken from its `src/BundleCacheFix.cs` as ideas. Load calls with a CRC value are left alone, copies that were not used for a long time are deleted at game start, and LZMA is detected from the block list in the UnityFS header. No source code was taken; the Bundle Cache is our own code. The package contains `NOTICE.txt` (in German) with this note and the MIT licence text.
- This is an **unofficial add-on**. It ships no code of BepInEx, HarmonyX, ValPerfPatcher or any other mod and hooks into BepInEx, HarmonyX and Unity at runtime only.
- Icon rendered with the author's own tools.

## Download

Releases are on Hexium: https://valheim.hexium.gg/mods/Valheim_Senfdeckel/Startup_Boost

## Building

C# 5, compiled with `csc` from .NET Framework 4 by the `Build-*.ps1` script in this repository. The script expects a
local Valheim dedicated server with BepInEx (and Path of Valheiman where needed) in a `server` folder next to the
`Tools` folder this project came from; adjust the paths to build elsewhere. Offline tests, where present, are in `test/`.

## License

All rights reserved. The source is published for reading and reference; no permission is granted to copy, modify or
redistribute it. See `LICENSE`.
