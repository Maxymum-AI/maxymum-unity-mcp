---
name: debug-scene
description: Diagnose Unity scene issues — check console logs, inspect hierarchy, test physics, verify components
---

Diagnose and debug issues in the current Unity scene. $ARGUMENTS

## Workflow

### 1. Gather information

- `console_get_error_count` — check for errors/warnings
- `console_get_logs` with `logType: "Error"` — read error details
- `scene_get_active` — confirm which scene is loaded
- `scene_get_hierarchy` — get the full object tree
- `editor_get_info` — check play state and Unity version

### 2. Inspect specific objects

- `gameobject_get_info` — get details on a suspect object (components, active state, tag, layer)
- `component_list` — see all components on an object
- `component_get_properties` — inspect serialized property values
- `transform_get` — check position/rotation/scale

### 3. Test physics and collisions

- `physics3d_raycast` — cast rays to test collision geometry (2D: `physics2d_raycast`)
- `physics3d_overlap_sphere` / `physics3d_overlap_box` — find objects in an area (2D: `physics2d_overlap_circle` / `physics2d_overlap_box`)
- `physics3d_get_settings` — check gravity and physics config (2D: `physics2d_get_settings`)

### 4. Check scripts and compilation

- `script_compile_check` — look for compile errors
- `script_read` — read script source code

### 5. Visual verification

- `screenshot_scene_view` — capture the scene view
- `screenshot_game_view` — capture what the player sees
- `screenshot_camera` — render from a specific camera

### 6. Test at runtime

- `editor_play` — enter play mode
- `console_get_logs` — check for runtime errors
- `editor_pause` / `editor_step` — step through frames
- `editor_stop` — exit play mode

## Tips

- Always check `console_get_error_count` first — most issues show up as console errors.
- Use `console_clear` before `editor_play` to isolate runtime errors from editor errors.
- Compare `gameobject_get_info` with expected state to spot missing components or wrong layers.
