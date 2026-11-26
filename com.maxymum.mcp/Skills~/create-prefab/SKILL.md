---
name: create-prefab
description: Create a Unity prefab from scratch — build a GameObject with components and materials, then save as prefab
---

Create a new prefab from scratch using MCP tools. $ARGUMENTS

## Workflow

### 1. Create the root GameObject

- `gameobject_create` or `gameobject_create_primitive` for the base object
- `gameobject_rename` if you need a specific name

### 2. Build the hierarchy

- `gameobject_create` for child objects
- `gameobject_reparent` to nest children under the root
- `gameobject_create_primitive` for visual sub-parts (Cube, Sphere, etc.)

### 3. Add components

- `component_add` for each needed component (e.g., `"Rigidbody"`, `"BoxCollider"`, `"AudioSource"`)
- `component_set_property` to configure component values
- `physics3d_add_rigidbody` / `physics3d_add_collider` as shortcuts for physics components (2D: `physics2d_add_rigidbody` / `physics2d_add_collider`)

### 4. Apply materials

- `material_create` to make a new material with a shader
- `material_set_color` / `material_set_float` / `material_set_texture` to configure it
- `material_assign` to apply it to the object's renderer

### 5. Position and scale

- `transform_set` with `space: "Local"` and any combination of `position`, `rotation` (euler), and `scale` for child offsets, sizing, and orientation

### 6. Save as prefab

- `asset_create_folder` if the target folder doesn't exist (e.g., `"Assets/Prefabs"`)
- `prefab_create` with the root object's `gameObjectPath` and the asset `path` (e.g., `"Assets/Prefabs/MyPrefab.prefab"`)

### 7. Verify

- `prefab_get_info` to confirm the prefab was created
- `screenshot_scene_view` to visually check the result
- `prefab_instantiate` to test spawning a copy

## Tips

- Set up the object in the scene first, then save as prefab — it's easier to iterate visually.
- Use `gameobject_set_tag` and `gameobject_set_layer` before saving to bake those into the prefab.
- Use `component_list_available` to discover component type names.
