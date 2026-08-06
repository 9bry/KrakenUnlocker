# Project conventions

- Release notes (GitHub release body) always start with exactly `## What's New` as the only heading — no version number or app name in the title (e.g. do NOT write "What's New in v1.10" or "What's New — KrakenXboxUnlocker").
- Release tags are named like `v1.10` (no prefix words) and versions live in `UpdateService.cs` (`CurrentVersion`) and `HomeViewModel.cs` (`ToolVersion`).
- Event data ships via the `Events-Data` branch of the release repo (9bry/KrakenUnlocker): `Events.zip` + `meta.json` at the branch root. `meta.json` must keep `"DataVersion": "1.0"` (matches `EventsVersion` in HomeViewModel) and a Timestamp newer than the last one to trigger client updates.
- The integrity check relies on the `KrakenXboxUnlocker.dll.sha256` release asset matching the exact DLL shipped in the release zip — never ship one without regenerating the other via `publish.ps1`.
- NEVER add guessed achievement event entries to `Events\Data.json` or claim "support" for achievements in release notes without a REAL captured event (e.g. a Fiddler capture of the game's own telemetry with the true `AchievementID`). Pattern-derived/inferred IDs (like `142 -> 116` on Windows or `137 -> 116` on Android Minecraft) were shipped in v1.10 and silently failed to unlock — do not repeat this. Achievement support ships only from genuine captures.
