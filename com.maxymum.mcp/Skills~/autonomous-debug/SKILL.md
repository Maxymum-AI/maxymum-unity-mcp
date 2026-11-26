---
name: autonomous-debug
description: Autonomously debug a Unity project — detect errors, analyze, fix, recompile, verify, iterate until resolved
---

Autonomously debug the Unity project without user involvement. $ARGUMENTS

## Context Detection

First, determine which mode you're operating in:

- **Unity-connected mode**: You have access to Maxymum Unity MCP tools like `debug_snapshot`, `debug_wait_for_compilation`, `editor_play`, `screenshot_game_view`, etc. Use the full Unity workflow below.
- **Standalone mode**: Maxymum Unity MCP tools are not available. Use `dotnet build` on the Unity-generated .sln file to check compilation, and edit files with Claude Code's built-in tools.

To detect: if `debug_snapshot` is in your available tools, you're in Unity-connected mode.

---

## Unity-Connected Workflow

### 1. Initial Assessment

- `debug_snapshot` — get error counts, recent errors, compile status, play state in one call
- `asset_validate` — check for missing references, broken shaders, broken dependencies
- Categorize: **compile errors** (fix first), **asset issues** (fix second), **runtime errors** (fix third), or **wrong behavior** (investigate)

### 2. Fix Compile Errors

For each compile error:

1. Read the error message — extract file path and line number
2. Read the source file (use Claude Code file reading)
3. Analyze the error and determine the fix
4. Edit the file (use Claude Code file editing)
5. `debug_wait_for_compilation` — wait for Unity to recompile (up to 120s)
6. Check the result — if errors remain, iterate
7. Max 5 iterations per error before trying a different approach

### 3. Fix Asset Issues

- `asset_find_missing_references` — locate broken prefabs/scenes
- For missing scripts: check if the script was renamed/moved, fix the reference
- For broken shaders: check shader compilation, fix or reassign
- For broken dependencies: identify what's missing and restore or remove the reference

### 4. Fix Runtime Errors

1. `console_clear` — start with a clean console
2. `editor_play` — enter play mode
3. `debug_wait_for_play_mode` with `targetState: "EnteredPlayMode"`
4. `debug_wait_for_seconds` with `seconds: 3` — let the game settle
5. `debug_snapshot` — check for runtime errors
6. If errors found:
   a. Read the stack trace to identify the source file and line
   b. Read the source file
   c. Analyze the error
   d. `editor_stop` — exit play mode
   e. Edit the fix
   f. `debug_wait_for_compilation` — wait for recompile
   g. Go back to step 1

### 5. Debug Wrong Behavior

When there are no errors but something isn't working correctly:

1. Add `Debug.Log("[MCP_DEBUG] variableName=" + variableName)` calls to suspect code
2. `debug_wait_for_compilation` — wait for recompile
3. `console_clear`
4. `editor_play`
5. `debug_wait_for_log_match` with `pattern: "\\[MCP_DEBUG\\]"` — capture debug output
6. Analyze the captured values — compare expected vs actual
7. `editor_stop`
8. Fix the root cause based on the analysis
9. Remove the `[MCP_DEBUG]` log lines
10. `debug_wait_for_compilation`
11. Verify the fix

### 6. Visual Verification

- `editor_play`
- `debug_wait_for_play_mode` with `targetState: "EnteredPlayMode"`
- `debug_wait_for_seconds` with `seconds: 2`
- `screenshot_game_view` — capture what the player sees
- `console_get_error_count` — confirm zero errors
- `editor_stop`

### 7. Test Verification

- `test_run_all` with `testMode: "EditMode"`
- `debug_wait_for_seconds` with `seconds: 10`
- `test_get_results` — check all tests pass

---

## Standalone Workflow (No Maxymum Unity MCP)

Use this when Maxymum Unity MCP tools are not available.

### 1. Find the Solution

- Look for `.sln` files in the Unity project root directory
- If none found, tell the user to open Unity and select Assets > Open C# Project to generate it

### 2. Build and Check Errors

- Run: `dotnet build "path/to/Project.sln" -c Debug --nologo -v quiet`
- Parse the output for errors: format is `file(line,col): error CODE: message`
- If dotnet is not available, try `msbuild` directly

### 3. Fix Compile Errors

For each error from the build output:

1. Read the file at the reported path and line
2. Analyze the error and determine the fix
3. Edit the file
4. Re-run `dotnet build` to verify
5. Iterate until clean

### 4. Limitations in Standalone Mode

- Cannot enter play mode or test runtime behavior
- Cannot take screenshots
- Cannot check for asset issues (missing references, broken shaders)
- Cannot run Unity tests
- Tell the user what was fixed and what still needs Unity to verify

---

## Completion Criteria

Stop iterating when ALL of these are true:
- Zero compile errors (via `debug_snapshot` or `dotnet build`)
- Zero asset validation issues (Unity mode only)
- Zero runtime errors after play mode test (Unity mode only)
- Visual verification via screenshot looks correct (Unity mode only)
- All tests pass (if tests exist for the affected code)

Max **10 total fix iterations** before reporting to the user what was tried and what remains broken.

## Tips

- Always fix compile errors first — runtime debugging requires code that compiles.
- Use `debug_wait_for_compilation` instead of polling `editor_get_info` for `isCompiling`.
- Use `debug_snapshot` to minimize tool call round-trips during iteration.
- In standalone mode, `build_dotnet` gives faster feedback than Unity's domain reload even when Unity IS running.
- When injecting `[MCP_DEBUG]` logs, always clean them up before finishing.
- If stuck after 3 iterations on the same error, try a fundamentally different approach.
- Use `asset_validate` early — broken asset references can cause confusing runtime errors.
