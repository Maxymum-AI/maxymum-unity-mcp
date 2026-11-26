---
name: build-ui
description: Build a Unity UI layout using MCP tools — canvas, buttons, text, panels, images, input fields, and layout groups
---

Build a Unity UI layout step-by-step using the MCP tools. $ARGUMENTS

## Workflow

1. **Check for existing Canvas** using `ui_get_canvas_info`. If none exists, create one with `ui_create_canvas`.

2. **Create the layout structure** top-down:
   - Use `ui_create_panel` for container panels
   - Use `ui_create_layout_group` (Horizontal/Vertical) to organize child elements
   - Use `ui_create_text` for labels and headings
   - Use `ui_create_button` for interactive buttons
   - Use `ui_create_image` for icons or decorative elements
   - Use `ui_create_input_field` for text input
   - Use `ui_create_scroll_view` for scrollable content areas

3. **Position and size elements** with `ui_set_rect_transform`. Omitted fields are left unchanged. Key properties:
   - `preset` — named anchor preset, the fastest path: `TopLeft`, `TopCenter`, `TopRight`, `MiddleLeft`, `Center`, `MiddleRight`, `BottomLeft`, `BottomCenter`, `BottomRight`, `StretchAll`, `StretchHorizontal`, `StretchVertical` (Stretch presets also zero the offsets). Explicit fields below override the preset.
   - `anchorMin` / `anchorMax` — anchoring within parent as `{x, y}` 0-1 (e.g., `{x: 0.5, y: 0.5}` for center)
   - `pivot` — element origin point `{x, y}` 0-1
   - `anchoredPosition` — offset from anchor `{x, y}`
   - `sizeDelta` — width/height in pixels `{x, y}` (ignored on stretched axes)
   - `offsetMin` / `offsetMax` — corner offsets for stretched elements

   Anchors matter: UI positioned only with `anchoredPosition`/`sizeDelta` will not survive a resolution change. Use a preset or explicit anchors so the layout holds at phone/tablet/desktop sizes (verify with `gameview_set_resolution` + `screenshot_game_view`).

4. **Style elements**:
   - `ui_set_text` to change text content
   - `ui_set_image_color` to change background/image colors

5. **Verify** the result using `screenshot_game_view` to see what the UI looks like.

## Tips

- All UI elements must be children of a Canvas. Specify `parentPath` as the hierarchy path (e.g., `"Canvas"` or `"Canvas/MainPanel"`).
- Use `gameobject_rename` if you need to rename UI elements after creation.
- Use `scene_get_hierarchy` to see the current object tree and confirm parent paths.
- Use `transform_set` with `space: "Local"` and any of `position`/`scale` for fine adjustments.
