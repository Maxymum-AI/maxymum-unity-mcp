---
name: agent-drivable-controller
description: Build or retrofit a character/player controller you can drive yourself in play mode — new Input System input, an agent-control toggle that frees the cursor and disables mouse-look, and an explicit look API (SetLook/LookAt) so injected input and a live user's mouse don't fight over the camera
---

Make a character/player controller drivable by the Play_* input tools during play mode. $ARGUMENTS

Reach for this whenever you author or edit a player controller you intend to drive yourself — walk it, aim it, jump it — to verify a feature in play mode. A controller built the ordinary way fights automation: mouse-look accumulates deltas that collide with a live user's mouse, a locked cursor captures the physical pointer, and legacy input can't be driven at all.

## Why the ordinary controller resists automation

- **Play_* tools inject at the device layer of the NEW Input System** (`play_press_key`, `play_tap_key`, `play_move_mouse`, `play_set_gamepad`). They cannot feed the legacy Input Manager (`UnityEngine.Input.GetAxis` / `GetKey`), which polls OS device state — a controller that reads legacy input receives nothing you inject.
- **Mouse-look is delta-based.** Camera rotation that accumulates the `Look` delta every frame is fed by BOTH your injected `play_move_mouse` deltas AND the human's real mouse. They fight, and aiming precisely by accumulating deltas is fragile.
- **`Cursor.lockState = Locked` captures and hides the physical mouse**, so pointer control is contested and a human can't hand off cleanly.

## Rules for an agent-drivable controller

1. **Read input via the new Input System** — a generated `InputActions` wrapper, or `Keyboard.current` / `Mouse.current` / `Gamepad.current`. Never `UnityEngine.Input.*`. Confirm the backend includes it (Project Settings → Player → Active Input Handling = "Input System Package" or "Both").
2. **Add an `agentControlled` toggle** — a serialized `bool` plus a runtime setter `SetAgentControlled(bool)`.
3. **When agentControlled is on:** do NOT lock/hide the cursor, and do NOT read mouse-look for camera rotation. Drive the camera only through the explicit API below.
4. **Expose deterministic look** — `SetLook(float yaw, float pitch)` (absolute body yaw + head pitch, clamped) and/or `LookAt(Vector3 worldPoint)`. Set orientation absolutely; never accumulate injected deltas.
5. **Keep movement on the Move action.** Walking still comes from the movement input, so injected keys drive it in both modes — only look changes.

A controller that follows these rules has an `agentControlled` field, `SetAgentControlled`, `SetLook`, `LookAt`, mouse-look gated off under agent control, and the cursor left free.

## Driving it (perceive → act → observe)

1. `editor_play` — enter play mode.
2. Turn on agent control and aim deterministically with `script_evaluate`, e.g.:
   - `FindObjectsByType<FirstPersonController>(FindObjectsSortMode.None)[0].SetAgentControlled(true);`
   - `...SetLook(90f, 0f);` or `...LookAt(GameObject.Find("Target").transform.position);`
3. Move with the Play_* tools — `play_press_key "W"` to hold forward, `play_tap_key "Space"` to jump, `play_release_key "*"` to stop everything.
4. Advance and observe — `editor_step` (one frame while paused), then `screenshot_game_view`; repeat.

## Notes

- The plugin sets the Input System's editor "Play Mode Input Behavior" to "all device input always goes to the Game view" on first injection. Injected input then reaches the game even when another editor window has focus. That only helps if the controller reads the NEW Input System (rule 1).
- Prefer `SetLook` / `LookAt` over `play_move_mouse` for aiming: absolute and deterministic, with no fight against the human's mouse and no delta drift. Use `play_move_mouse` only for genuine pointer/UI interaction.
