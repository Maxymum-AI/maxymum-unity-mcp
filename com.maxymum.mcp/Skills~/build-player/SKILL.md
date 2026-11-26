---
name: build-player
description: Produce an actual player build (Standalone, iOS, Android, WebGL) and report size/errors
---

Build a player using MCP tools. $ARGUMENTS

## Prerequisites

- Active scenes set up in Build Settings (`build_get_settings` to check, `build_add_scene` to add).
- Target platform installed (use `build_switch_platform` if needed — requires approval and triggers a slow target swap).

## Workflow

1. **Check current setup**:
   - `build_get_settings` — confirm `activeBuildTarget` and that scenes are listed.
   - `build_get_player_settings` — confirm productName / companyName / version.
   - If anything's wrong, `build_set_player_settings` and `build_add_scene` / `build_remove_scene` / `build_set_scene_order`.

2. **Pick an output path**:
   - Standalone: file path ending in `.exe` (Windows), no extension (macOS/Linux).
   - iOS / Android / WebGL: directory path.
   - Relative paths resolve from the project root.

3. **Build**:
   - `build_player` with `outputPath` and (optionally) `target`, `developmentBuild`, `cleanBuildCache`.
   - This is **long-running** (minutes for non-trivial projects) and **blocks the editor**.
   - Returns a structured BuildReport: `success`, `result`, `totalSizeBytes`, `totalTimeSeconds`, `errors`, `warnings`, `topFiles`.

4. **Inspect the report**:
   - If `success` is false, read `errors` and `result` (e.g. `Failed`, `Cancelled`).
   - `topFiles` shows the largest files in the build — useful for spotting bloat.

5. **Iterate**:
   - For asset bloat, look at `topFiles[].path` — large textures, models, audio files surface here.
   - Use `asset_find_unused` to find candidates for removal.
   - Use `asset_get_dependencies` on suspect prefabs/scenes to trace bloat.

## Tips

- Pass `cleanBuildCache: true` if you suspect the incremental build cache has stale state (slower but correct).
- Pass `developmentBuild: true` while iterating — keeps debug symbols and Profiler hookups.
- For Addressables-based projects, run `addressables_build` **before** `build_player` so the bundles are current.
- For automated CI, run Unity in batch mode instead of calling `build_player` from an MCP client. This tool is for ad hoc, iterative work.
