---
name: bake-lighting
description: Set up baked lighting for a scene — light probes, reflection probes, lightmap settings — and bake
---

Bake static lighting for a scene using MCP tools. $ARGUMENTS

## Prerequisites

- Scene contains static geometry — non-static objects don't bake into lightmaps.
- Use `gameobject_set_static` to mark renderers as static where appropriate.

## Workflow

1. **Mark static geometry**:
   - `scene_get_hierarchy` to see what's in the scene.
   - `gameobject_set_static` on each non-moving renderer (walls, floors, props that don't animate) — sets all flags at once.
   - For finer control use `gameobject_set_static_flags` (e.g. `contributeGI: true` without occlusion/batching flags; `includeChildren: true` for whole subtrees). `gameobject_get_static_flags` reads the current flags back.
   - Skip dynamic objects (player, NPCs, projectiles) — they use light probes instead.

2. **Place light probes** (covers dynamic objects):
   - `lighting_add_light_probe_group` with bounds covering the playable area and `probesPerAxis: 4` or higher.
   - Larger volumes need more probes; tighter spaces need fewer.

3. **Place reflection probes** (covers reflective materials):
   - `lighting_add_reflection_probe` near each distinct lighting environment (each room, outside vs inside).
   - Mode `Baked` for static scenes; `Realtime` only if reflections need to update at runtime.

4. **Configure baking**:
   - `lighting_get_settings` to see current LightingSettings (lightmapper, sample counts, max size).
   - `lighting_set_settings` to change them. If the scene has no LightingSettings asset assigned, the tool creates and assigns one (default `Assets/LightingSettings.asset`, override with `saveAssetPath`).
   - For draft bakes use low sample counts (`lighting_set_settings` with `directSampleCount: 8`, `indirectSampleCount: 64`) — fast but noisy.
   - For final bakes raise samples (`directSampleCount: 32`, `indirectSampleCount: 512`) — slow but clean.
   - `lightmapper: "ProgressiveGPU"` is much faster when the machine has a capable GPU; fall back to `ProgressiveCPU` if GPU bakes fail.

5. **Bake**:
   - `lighting_bake` — kicks off the bake. Long-running.
   - Watch console with `console_get_logs` for progress / errors.

6. **Verify**:
   - `screenshot_scene_view` to see the result.
   - `screenshot_game_view` for the in-game view.
   - Compare against an unlit reference if needed.

## Tips

- Bakes can take from seconds to hours depending on resolution and sample count. Start low, iterate, then raise quality.
- If reflection probes look wrong, check that reflective materials have `_GlossMapScale` / smoothness > 0.
- `lighting_get_environment` shows skybox / ambient color — affects baked lighting in subtle ways.
- Save the scene before baking — a domain reload mid-bake will restart from scratch.
