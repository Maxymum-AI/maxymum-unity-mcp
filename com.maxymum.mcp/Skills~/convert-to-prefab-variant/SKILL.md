---
name: convert-to-prefab-variant
description: Convert a regular prefab into a variant of another prefab, or audit existing variants
---

Author and audit prefab variants using MCP tools. $ARGUMENTS

## When to use

- You have a base prefab (e.g. `Enemy.prefab`) and want specialized versions (`FastEnemy.prefab`, `BossEnemy.prefab`) that inherit base behavior but tweak a few properties.
- You suspect a prefab "should be" a variant but isn't — and the team has been duplicating the base prefab + manually editing it (a common drift source).

## Workflow

1. **Find the base and instance**:
   - `asset_find` with the base prefab's name to confirm its path.
   - `prefab_get_info` on the would-be-variant to see its current state: `prefabAssetType` (`Regular`, `Variant`, `Model`), `isVariant`, and for variants `basePrefabPath`.

2. **Create a variant from a scene instance**:
   - `prefab_instantiate` the base prefab into the scene (or use an existing instance — it must be the instance root).
   - Apply your tweaks via `transform_set`, `component_set_property`, etc.
   - `prefab_create_variant` with the instance and a save path. The instance's current overrides become the variant's overrides, and the scene instance reconnects to the new variant. The result reports `basePrefabPath` and verifies `isVariant`.

3. **For a regular prefab you want to retroactively make a variant**:
   - Unity has no API that converts in place, but the tools script the whole path. `prefab_instantiate` the base, apply the old prefab's differences, run `prefab_create_variant`, then `asset_delete` the old non-variant (after re-pointing references).

4. **Audit existing variants**:
   - `asset_find` for `*Variant*` or by directory.
   - For each: `prefab_get_info` shows `prefabAssetType`, `isVariant`, `basePrefabPath`, and — for scene instances — `overrideCounts` (`propertyOverrides`, `addedComponents`, `addedGameObjects`, `removedComponents`).
   - `prefab_get_overrides` on a scene instance lists the actual overrides per category: which objects carry property overrides, which components/GameObjects were added, which components were removed (each list capped at 100 with `*Truncated` flags).

## Override hygiene

- A variant's whole point is overrides — small, intentional tweaks. If a variant has 50+ overrides, it's drifted from its base and should probably be a separate prefab.
- `prefab_apply_property_override` / `prefab_revert_property_override` operate on a single serialized property (e.g. `m_IsTrigger` on `BoxCollider`) — prefer these for surgical fixes; `propertyPath` uses serialized names, discover them with `component_get_properties`. Both return a Conflict if the property isn't actually overridden.
- `prefab_apply_overrides` propagates ALL of an instance's overrides back to its source — use sparingly, accidentally promoting per-instance tweaks to the base is hard to undo.
- `prefab_revert_overrides` resets ALL of an instance's overrides to match its source — useful when a variant instance has been over-edited.

## Tips

- Variants stack: a variant of a variant is fine and behaves predictably.
- If a base prefab gains a new component, all variants automatically pick it up (good).
- If a base prefab removes a component, variants that overrode that component throw warnings — fix during the change, not later.
- Use `asset_find_missing_references` after any prefab restructure to catch broken refs across scenes.
