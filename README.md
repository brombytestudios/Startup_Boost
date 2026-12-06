![Startup Boost](https://cdn.hexium.gg/upload/3548/images/bd560738bb269bf2c866db87.png)

# Startup Boost

> **Unofficial add-on** by Valheim_Senfdeckel. It is not made, supported or endorsed by the authors of BepInEx or HarmonyX, or of the mods whose startup it speeds up.

Shortens the start of a Valheim client or server that runs many mods, without changing any setting value or game behaviour. It removes two startup costs: BepInEx rewrites a config file on every single setting that a mod registers, and HarmonyX searches all loaded types on every type-name lookup.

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

If a patch cannot be applied (for example with another BepInEx or HarmonyX version), the plugin logs a warning and that part stays off.

## Installation

Install with a mod manager (for example Gale), or put the DLL into `BepInEx/plugins/Valheim_Senfdeckel-Startup_Boost/`.

**Server and clients, each on its own.** It works on each side independently and does not need to be installed on both. Settings take effect from the next start. To remove it, delete the folder.

The plugin's GUID starts with `___`, so BepInEx loads it before all other plugins.

## Configuration

`BepInEx/config/___senfdeckel.startupboost.cfg` (the descriptions in the file are in German for now):

| Section | Setting | Default | Meaning |
|---|---|---|---|
| 1 - Config Batch | Enabled | true | Write config files once after game start instead of once per setting; values do not change |
| 2 - Type Name Cache | Enabled | true | Answer Harmony's type lookup from a dictionary; same result as the original |

Temporary files for the comparison are written to `BepInEx/cache/StartupBoost` and removed again.

## Compatibility and status

- Requires BepInEx. No other dependencies; it does not need Path of Valheiman or Jötunn.
- In use since 2026-12-05 on our hosted dedicated server (Linux, 75 plugins) and in our players' modpack.
- Measured on local test copies with a large modpack (73 plugins on the server, 93 on the client), by comparing runs without and with the plugin:
  - Server, with four large configs deleted beforehand (like a first install): time spent on config saving 55.0 s to 0 s, type lookups 19.4 s to 1.5 s. With existing configs the saving is smaller.
  - Client: config saving 35.7 s to 0 s, type lookups 14.5 s to 2.6 s.
  - The config folders were the same afterwards: on the server 284 of 288 files byte-identical and the other four differ only in timestamps; on the client 295 of 299 byte-identical, the other four with equal keys and values.
- Offline test project with 38 checks (same files and values with and without batching; unchanged files are not touched; type lookups equal to the original for 842 names).
- Not tested: other modpacks and other PCs than ours. How much time you save depends on your mods.

## Credits

- BepInEx: plugin framework and config system; its `ConfigFile` class is patched at runtime.
- HarmonyX: the patching library; its `AccessTools.TypeByName` is answered from a dictionary.
- This is an **unofficial add-on**. It ships no code of BepInEx, HarmonyX or any other mod and hooks into them at runtime only.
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
