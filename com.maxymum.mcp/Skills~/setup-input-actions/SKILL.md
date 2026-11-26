---
name: setup-input-actions
description: Inspect and explain Input System action assets, action maps, and bindings
---

Explore the new Input System (com.unity.inputsystem) setup using MCP tools. $ARGUMENTS

## Prerequisites

- The com.unity.inputsystem package must be installed. `input_list_assets` returns a `MissingPackage` error otherwise.
- Player Settings > Active Input Handling must include "Input System Package" (or "Both").

## Workflow (read-only inspection)

1. **Find action assets**:
   - `input_list_assets` — every `.inputactions` asset, with map / action counts.
   - If empty, there are no action assets in the project — create one in the editor (Project window > right-click > Create > Input Actions).

2. **Inspect a specific asset**:
   - `input_get_asset_info` with the asset path.
   - Returns the full structure: maps → actions (with type and expectedControlType) → bindings (with path, groups, interactions).

3. **Reconcile with code**:
   - For an action `"Player/Move"`, code typically references it via the generated C# class or `actions.FindAction("Move")`.
   - Use `script_find_by_type` and `reflection_find_subclasses` to locate the consumers.

## Common questions this skill answers

- "What actions exist for the player?" → `input_list_assets` then `input_get_asset_info` on the player's asset.
- "What's bound to spacebar?" → search the `bindings[].path` arrays for `"<Keyboard>/space"`.
- "Why doesn't this binding fire?" → check the action's `type` (Button / Value / PassThrough) and the `interactions` (Press, Hold, Tap…).

## Editing

This skill is **read-only** today. To create action assets, action maps, or bindings, use the editor's UI directly (Window > Input Actions Editor) or modify the underlying JSON of the `.inputactions` asset via `script_update`.

## Tips

- `input_get_asset_info` truncates nothing — large assets can return a lot of JSON. Pre-filter on the client side if needed.
- The Input Debugger (Window > Analysis > Input Debugger) is the fastest way to confirm a binding fires at runtime. No MCP tool replicates that view.
