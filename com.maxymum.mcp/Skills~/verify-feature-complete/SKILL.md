---
name: verify-feature-complete
description: What counts as "done" for a runtime feature — clean compile and a static screenshot are necessary but never sufficient; observed behavior under play mode is the bar
---

Verify a runtime feature actually works before declaring it complete. $ARGUMENTS

## The signal hierarchy

Each lower row is *necessary* but not sufficient on its own. You must clear every applicable row.

| Signal | What it proves | What it doesn't prove |
|---|---|---|
| Code compiles cleanly | Syntax and references are valid | The code runs without exception |
| Components attach without error | Types resolved, prefab/scene wiring took | Awake/Start don't throw |
| Play mode enters without console errors | Awake/Start ran on every active object | The feature actually does what was asked |
| Static screenshot of game view | The camera is rendering something | Input handling, gameplay logic, state transitions |
| **Observed behavior under input** | The feature works | (the bar) |
| Asserted behavior via logs / debug HUD | The feature works *and* can be regressed against later | — |

A static screenshot showing "blue sky" or "the scene loaded" is the *third* row of evidence — never the last.

`play_verify` does the whole observed-behaviour check in one call: in play mode it runs input steps (`play_*` tools, `editor_step`), samples the members you name every frame, and returns `passed` with each expectation's observed value, new console errors, and `framesAdvanced` — a result with `framesAdvanced: 0` proves nothing.

## Required checks per feature class

### Movement / controller / camera

- `editor_play`, wait 1-2 seconds.
- `console_get_logs` — fail on any NullReference / division-by-zero / missing-component error.
- Use the input you wired up (WASD, mouse, gamepad). Confirm each axis independently.
- Use a debug HUD MonoBehaviour that draws `velocity / grounded / pitch / current state` via `OnGUI` or a TMP overlay. Without this, all you can claim is "it didn't error" — not "it works."

### UI / interaction

- Enter play mode, click / type the interaction.
- Verify the state change via `screenshot_game_view` *or* by reading the underlying serialized state via `component_get_property`.
- Test the unhappy paths: empty input, max input, invalid input.

### Async / network / IO

- A successful single call doesn't prove correctness. Force the failure paths: missing file, network down (disconnect or block in code), cancellation mid-flight.
- Logs are mandatory here — observability *is* the feature.

### Editor tooling

- Run the tool from a clean editor state.
- Run it twice in a row — many editor tools accidentally rely on state from the previous run.
- Run it on the edge cases that the LLM is most likely to miss: empty scene, scene with the target already present, multi-scene setup.

## Forbidden claims

- "It works" — without naming what you verified.
- "Should work" — if you didn't run it, say you didn't run it.
- "I tested it" — when the test was opening the editor, not exercising the feature.
- "The screenshot confirms it" — unless the screenshot literally shows the result of the input you sent (mid-jump, mid-rotation, post-click state).

## When verification isn't possible

If you genuinely cannot enter play mode (the user is away, the project is in a state that won't enter play, a different domain reload is pending), state that explicitly:

> "I cannot run play mode in this session, so I have not observed the controller behavior. The code compiles and components attach cleanly. Once you can enter play mode, watch for X / Y / Z."

A truthful "not verified" beats a confident "looks good" every time.
