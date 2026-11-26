---
name: run-tests
description: Run Unity tests and iterate on failures — discover, execute, diagnose, and fix until green
---

Run tests and fix failures. $ARGUMENTS

## Workflow

### 1. Discover tests

- `test_list` with `testMode: "EditMode"` — list all EditMode tests
- `test_list` with `testMode: "PlayMode"` — list all PlayMode tests

### 2. Run tests

**Run everything:**
- `test_run_all` with `testMode: "EditMode"` — runs all EditMode tests and WAITS: the result includes per-test totals and failure details inline (faster, run first)
- `test_run_all` with `testMode: "PlayMode"` — starts the run and returns immediately (PlayMode reloads the domain); poll `test_get_results` until `status` is `"finished"`

**Run specific tests:**
- `test_run_by_name` with the full test name (e.g., `"Maxymum.Mcp.Editor.Tests.SkillManagerTests.ScanAll_EmptyDirectory_ReturnsEmpty"`)

### 3. Check results

- `test_get_results` — real results of the last run: `status` (none/running/finished/cancelled), passed/failed/skipped counts, and each failure's message + stack trace
- Runs are refused while a loaded scene has unsaved changes (the Test Runner would otherwise block the editor on a save dialog): save with `scene_save`, or ask the user whether to save or discard, then start again
- `test_cancel_run` — stops a run started with `test_run_all` / `test_run_by_name` that is no longer wanted; it stops after the current test, then `test_get_results` reports `status: "cancelled"`
- For EditMode runs the same payload already came back from `test_run_all` — no second call needed
- `console_get_logs` with `logType: "Error"` — check for errors thrown during tests (runtime errors that aren't assertion failures)

### 4. Diagnose failures

When a test fails:

1. **Read the failure** from the run result / `test_get_results` — each failure carries the assertion message and stack trace; use `console_get_logs` for additional runtime errors
2. **Read the test code** with `script_read` to understand what was expected
3. **Read the source code** with `script_read` to understand actual behavior
4. **Check for compile errors** with `script_compile_check`

Common failure patterns:
- `Assert.AreEqual` failed → expected vs actual mismatch, check the logic
- `NullReferenceException` → missing setup, uninitialized dependency
- `MissingReferenceException` → destroyed Unity object still referenced
- Test not found → check assembly references in `.asmdef`, ensure `UNITY_INCLUDE_TESTS` constraint

### 5. Fix and re-run

- Fix the source code or test using `script_update`
- Wait for recompilation: `script_compile_check` (check `isCompiling`)
- Re-run the specific failing test: `test_run_by_name`
- Check results again: `test_get_results`

### 6. Iterate until green

Repeat steps 3-5 for each failing test. Work through failures one at a time:

1. Pick the simplest/first failure
2. Diagnose and fix
3. Re-run just that test
4. Move to the next failure
5. Once all individual fixes are done, run the full suite again with `test_run_all`

### 7. Final verification

- `console_clear` — clean slate
- `test_run_all` with `testMode: "EditMode"` — full EditMode run; confirm `failed: 0` in the result
- `test_run_all` with `testMode: "PlayMode"` — then poll `test_get_results` until `status: "finished"` and confirm `failed: 0`
- `console_get_error_count` — confirm zero errors

## Tips

- Always run EditMode tests first — they're faster and catch most logic issues.
- Use `console_clear` before a test run to isolate test errors from editor noise.
- If tests hang, check if PlayMode tests are waiting on frames (`yield return null`) in a scene that isn't properly set up.
- After fixing source code, Unity needs to recompile before tests see the change — poll `script_compile_check` for `isCompiling: false`.
- Use `test_run_by_name` during iteration — running the full suite every time wastes time.
