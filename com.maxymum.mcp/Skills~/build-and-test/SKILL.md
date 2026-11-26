---
name: build-and-test
description: Build the Unity project and run tests, diagnose and fix any failures
---

Build and test the Unity project. $ARGUMENTS

## Workflow

### 1. Pre-flight checks

- `script_compile_check` — ensure no compilation errors before proceeding
- `console_get_error_count` — check for existing errors
- `console_clear` — start with a clean console

### 2. Run tests

- `test_list` — discover available tests
- `test_run_all` with `testMode: "EditMode"` — run edit-mode tests first (faster)
- `test_get_results` — check results
- `test_run_all` with `testMode: "PlayMode"` — run play-mode tests
- `test_get_results` — check results
- If a specific test fails, use `test_run_by_name` to re-run it in isolation

### 3. Check build settings

- `build_get_settings` — verify target platform and scene list
- `build_get_player_settings` — verify product name, version, company
- `build_add_scene` / `build_remove_scene` — fix scene list if needed

### 4. Diagnose failures

If tests fail:
- Read the test failure message from `test_get_results`
- Use `script_read` to examine the failing test
- Use `console_get_logs` with `logType: "Error"` for runtime errors
- Fix the issue and re-run with `test_run_by_name`

If compilation fails:
- Read errors from `script_compile_check`
- Use `script_read` to examine the problematic file
- Fix with `script_update` and re-check

### 5. Verify

- `console_get_error_count` — confirm zero errors
- `test_get_results` — confirm all tests pass
