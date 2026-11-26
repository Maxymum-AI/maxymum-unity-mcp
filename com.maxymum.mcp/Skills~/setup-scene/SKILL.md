---
name: setup-scene
description: Set up a new Unity scene with GameObjects, lighting, and camera positioning
---

Set up a Unity scene using MCP tools. $ARGUMENTS

## Workflow

1. **Create or open a scene**:
   - `scene_create` for a fresh scene, or `scene_open` to load an existing one
   - `scene_get_active` to confirm which scene is active

2. **Set up the ground/environment**:
   - `gameobject_create_primitive` with type `"Plane"` for a ground plane
   - `transform_set` with `scale: {x:10, y:1, z:10}` to resize it (e.g., a large floor)
   - `material_create` with an appropriate shader, then `material_assign` to apply it

3. **Position the camera**:
   - `gameobject_find` to locate `"Main Camera"`
   - `transform_set` with `position: {x:0, y:5, z:-10}` to move it (e.g., for an overview)
   - `transform_look_at` to aim it at a target position

4. **Set up lighting**:
   - `lighting_create` to add Directional/Point/Spot lights
   - `lighting_set_color` and `lighting_set_intensity` to tune them
   - `lighting_set_ambient` for ambient/environment lighting

5. **Add scene objects**:
   - `gameobject_create_primitive` for basic shapes
   - `prefab_instantiate` for existing prefabs (its x/y/z are LOCAL to `parentPath`; world only at the scene root)
   - `gameobject_create` + `component_add` for custom objects
   - `transform_set` with `position`, `rotation`, and/or `scale` to place them (pass any combination; `space` defaults to World)

6. **Verify** with `screenshot_scene_view` or `screenshot_game_view`.

7. **Save** with `scene_save` (pass an optional `path` to save as a new scene).

## Tips

- Use `scene_get_hierarchy` at any point to see the full object tree.
- Use `gameobject_reparent` to organize objects under empty parent containers.
- Use `gameobject_set_static` on non-moving objects for baking optimizations.
