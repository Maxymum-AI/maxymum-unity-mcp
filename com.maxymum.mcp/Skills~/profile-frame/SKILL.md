---
name: profile-frame
description: Capture and interpret a profiler frame — markers, memory, draw calls
---

Profile a single representative frame using MCP tools. $ARGUMENTS

## When to use

- "This scene drops to 30fps when X happens" — capture a frame during X.
- After a performance change, to compare before/after.
- Before shipping, as a sanity check.

## Workflow

1. **Get the editor into a representative state**:
   - `editor_play` to enter play mode.
   - Drive the scene to the moment you want to profile (e.g. spawn 100 enemies, open the worst UI).

2. **Capture profiler stats**:
   - `profiler_snapshot` — FPS, memory, rendering counts, audio.
   - This is the "headline" view: are we GPU-bound (high SetPass/triangles) or CPU-bound (low FPS with low draw calls)?

3. **Sample specific markers across N frames**:
   - `profiler_record_markers` with the suspect markers and `frames: 120` for a stable average.
   - Useful markers:
     - `PlayerLoop` — total CPU per frame.
     - `Camera.Render` — render thread cost.
     - `GC.Alloc` — heap allocations (count, not bytes).
     - `Physics.Simulate` — physics step cost.
     - `Animator.Update` — animator cost.
   - Custom user markers (`Profiler.BeginSample("MyLoop")`) are also samplable here.

4. **Save a deep recording for the Profiler window**:
   - `profiler_save_data` with `recordSeconds: 5` to capture 5s of data into a `.raw` file.
   - User opens the file in Window > Analysis > Profiler > Load — full per-frame inspection.

5. **For memory**:
   - `profiler_take_memory_snapshot` — captures a `.snap` file (`managedObjects: false` for a small, native-only one).
   - `profiler_read_memory_snapshot` — reads it a page at a time: `view: summary` first, then `types`, `objects`
     (with `type: "Texture2D"`), `areas` or `roots`, narrowed with `search` and paged with `offset`/`limit`.
   - Compare two snapshots (before / after a leak) with `comparePath` set to the earlier one to see what's accumulating.

## Reading the numbers

| Symptom | Likely cause |
|---|---|
| Low FPS, low draw calls | CPU-bound; check `PlayerLoop` markers, `GC.Alloc`, custom Update logic |
| Low FPS, high draw calls | GPU-bound; static flags, batching, shader complexity |
| Memory creeping up | Texture/mesh leaks, untracked instantiations — use Memory Profiler |
| Spikes every N frames | GC collection — kill allocations in the hot path |

## Tips

- A single frame can lie. Always sample many frames (`frames >= 60`) for stable averages.
- Domain reload while profiling resets the recorder — don't edit scripts mid-capture.
- The Profiler itself has overhead (~10–15%); compare relative numbers, not absolute.
