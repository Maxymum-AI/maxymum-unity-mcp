---
name: optimize-scene
description: Audit a scene for performance issues — draw calls, batches, GC alloc, static flags, asset bloat
---

Audit a scene for runtime perf using MCP tools. $ARGUMENTS

## Workflow

1. **Establish a baseline**:
   - `editor_play` to enter play mode.
   - `profiler_snapshot` — captures FPS, memory, draw calls, batches, SetPass calls.
   - Note the numbers; these are the "before" baseline.

2. **Sample hot markers**:
   - `profiler_record_markers` with markers like `["PlayerLoop", "Camera.Render", "Render.OpaqueGeometry", "GC.Alloc"]` over 60+ frames.
   - High `Camera.Render` → too many draw calls or expensive shaders.
   - High `GC.Alloc` count → garbage being generated each frame (zero-alloc target for prod).
   - High `PlayerLoop` not explained by Render → custom scripts hogging CPU.

3. **Find static-flag misses** (causes broken batching):
   - `gameobject_query` with predicate `componentsRequired: ["MeshRenderer"]` and `staticFlags: false`.
   - Anything that's not moving should be static — `gameobject_set_static` to flip.

4. **Find oversized assets**:
   - `asset_find_unused` — candidates for deletion.
   - For top consumers, `asset_get_info` returns `fileSize`.
   - Models: `model_stats` to spot poly-heavy meshes.

5. **Check the scene's reverse-dependency cost**:
   - `asset_get_reverse_dependencies` on suspected heavy assets.
   - Split rarely-used content into Addressables / AssetBundles to defer loading.

6. **Re-baseline**:
   - After changes, re-run `profiler_snapshot` and compare.
   - Drop in batches / SetPass calls / GC.Alloc indicates progress.

## Common wins (rank-ordered)

1. **Static + GPU instancing** — biggest draw-call reduction for repeated meshes.
2. **Texture compression / mipmaps** — biggest VRAM win.
3. **Shadow distance + cascade count** — easy frame-time win, often invisible to the player.
4. **Audio decompression** — DecompressOnLoad uses memory; CompressedInMemory uses CPU. Pick per clip.
5. **Object pooling** — replaces Instantiate/Destroy churn with reuse, kills GC.Alloc spikes.

## Tips

- Don't optimize blindly — the profiler reveals where time goes; profile-guided wins are 10× more durable than guesses.
- Avoid `string` concat / interpolation in `Update()` — biggest GC.Alloc footgun.
- `Camera.cullingMask` can drop entire layers from a render pass — cheap UI/effects camera trick.
