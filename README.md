# Startup Boost

> **Unofficial** add-on by Valheim_Senfdeckel. It is not made, supported or endorsed by the authors of BepInEx or HarmonyX, or of the mods whose startup it speeds up.

BepInEx plugin that shortens the start of a Valheim client or server running many mods, without changing any setting value or game behaviour. It removes two startup costs: BepInEx rewriting a config file on every single setting that gets bound, and HarmonyX searching all loaded types on every type-name lookup.

## What it does

**Config Batch**

- BepInEx saves a `.cfg` file completely on every bind. While the chainloader runs, a Harmony prefix on `ConfigFile.Save()` holds every save back and remembers which file wants to be saved.
- When BepInEx logs "Chainloader startup complete" (at the latest in the first frame after the plugin starts, or at game exit), each affected file is written once, in the order of its last save request. After that, every save goes through immediately again (in-game settings changes work as usual).
- What is written is always the current in-memory state. Values, defaults, orphaned entries and config sync are unchanged; only the time of writing changes.
- A file is only written if its content would differ from what is on disk. The real `ConfigFile.Save()` writes into a temporary file (the file path is switched briefly under BepInEx's own IO lock), the bytes are compared, and the target is only touched if they differ. This way file watchers of other mods do not see a write for unchanged files.
- Prefixes on `ConfigFile.Reload()` and on the `ConfigFile` constructor write any held state of the same file first, so a mod that reloads or opens a file during startup sees the same state as without batching.
- If the comparison fails, the file is saved directly with the normal `Save()` and a warning is logged.

**Type Name Cache**

- HarmonyX's `AccessTools.TypeByName(string)` searches the types of all assemblies on every call. A Harmony prefix answers the lookup from a dictionary instead.
- The order matches the original (checked against HarmonyX 2.9): `Type.GetType(name)` first, then the first type with a matching `FullName`, then the first with a matching `Name`, in AppDomain assembly order and skipping `Microsoft.VisualStudio*` assemblies.
- New assemblies are added when the number of loaded assemblies changes.
- If dynamic assemblies or assemblies with unreadable types exist, a short-name miss in the dictionary is left to the original method. Anything not in the dictionary goes to the original, with the same warning as before.

If a patch cannot be applied (for example because a method is missing in another BepInEx or HarmonyX version), the plugin logs a warning and that part stays off.

## Requirements

- Valheim with BepInEx.
- No dependencies on other plugins (no `BepInDependency`), no Jotunn, no network check.
- The plugin GUID starts with `___`, so BepInEx loads it before all other plugins.

## Installation

Put the DLL into `BepInEx/plugins/Senfdeckel-StartupBoost/`.

Server and clients: it works on each side independently and does not need to be installed on both. Settings take effect from the next start. To remove it, set both switches to `false` or delete the folder.

## Configuration

`BepInEx/config/___senfdeckel.startupboost.cfg` (descriptions in the file are in German):

| Section | Setting | Default | Meaning |
|---|---|---|---|
| 1 - Config Batch | Enabled | true | Write config files collected during game start (each file once instead of once per entry); values do not change |
| 2 - Type Name Cache | Enabled | true | Answer Harmony's type lookup (`AccessTools.TypeByName`) from a dictionary instead of searching all types each time; same result as the original |

Temporary files for the comparison are written to `BepInEx/cache/StartupBoost` and removed again.

## Status

- Offline test project with 38 checks: seven startup scenarios with and without batching give byte-identical files and identical values (new file with 200 entries, existing file with an orphaned entry, reload, two `ConfigFile` objects on one file, another thread, a file never saved, an unchanged existing file). An unchanged file is not touched (modification time stays, a `FileSystemWatcher` sees no event), and saves are immediate after the end of the startup phase. `TypeByName` returned the same result as the real original for 842 names out of 54,247 types, including ambiguous short names, nested and generic types, late-loaded and dynamic assemblies.
- Checked on local test copies of a dedicated server and a client, each with a large modpack (73 plugins on the server, 93 on the client), by comparing runs without and with the plugin:
  - Server config folder: 284 of 288 files byte-identical; the four others differ only in timestamps. Client: 295 of 299 files byte-identical, and in the remaining four all keys and values are equal.
  - Same plugin list and order and comparable error lines in the logs.
  - After startup, saving writes immediately again.
  - `TypeByName` results were compared with the original logic in game: 199 of 200 names equal on the client (one could not be loaded at call time and went to the original), 167 of 167 on the server, none different.
  - Server, with four large configs deleted beforehand (like a first install): time spent on config saving 55.0 s to 0 s, `TypeByName` 19.4 s to 1.5 s, chainloader finished at 228.7 s without and 124.5 s with the plugin. Part of that difference is background load of the run without the plugin. With existing configs the config part is smaller (about 39 s on the server and 33 to 36 s on the client in earlier prototype measurements).
  - Client: config saving 35.7 s to 0 s, `TypeByName` 14.5 s to 2.6 s. The total start time of that run is noisy because of other load on the machine.
- Not tested: a full play session in a world with the plugin (config sync in multiplayer, changing settings in game), Linux hosts, other PCs.

## Credits

- BepInEx: plugin framework and config system; its `ConfigFile` class (`Save`, `Reload`, constructor) is patched at runtime.
- HarmonyX (the Harmony library used by BepInEx): the patching library, and its `AccessTools.TypeByName` method is answered from a dictionary.

This is an unofficial add-on. It ships no code of BepInEx, HarmonyX or any other mod and hooks into them at runtime only.

## Building

C# 5, compiled with `csc` from .NET Framework 4 by the `Build-*.ps1` script in this repository. The script expects a
local Valheim dedicated server with BepInEx (and Path of Valheiman where needed) in a `server` folder next to the
`Tools` folder this project came from; adjust the paths to build elsewhere. Offline tests, where present, are in `test/`.

## License

All rights reserved. The source is published for reading and reference; no permission is granted to copy, modify or
redistribute it. See `LICENSE`.
