---
name: create-tests
description: Create Unity NUnit tests for a class or feature — EditMode or PlayMode, with proper assembly setup
---

Create tests for $ARGUMENTS.

## Workflow

### 1. Understand what to test

- Use `script_read` to read the source code of the class or feature being tested.
- Use `script_list` to find related files if the scope is broad.
- Identify testable methods: public API, edge cases, error paths, state transitions.

### 2. Choose test mode

| Mode | When to use | Runs in |
|------|-------------|---------|
| **EditMode** | Pure logic, utilities, serialization, anything that doesn't need MonoBehaviour lifecycle | Editor, no scene required |
| **PlayMode** | MonoBehaviour callbacks (Start, Update), coroutines, physics, scene-dependent logic | Simulated runtime with scenes |

Default to **EditMode** unless the code requires a running scene or MonoBehaviour lifecycle.

### 3. Set up test assembly (if needed)

Check if a test assembly definition already exists:
- Use `asset_find` with filter `"t:AssemblyDefinitionAsset"` to list all `.asmdef` files.
- If a `Tests/Editor/` folder with an `.asmdef` exists, use it.

If not, create one:

```json
{
  "name": "Tests.Editor",
  "rootNamespace": "",
  "references": [
    "com.maxymum.mcp"  // Add references to assemblies you're testing
  ],
  "includePlatforms": ["Editor"],
  "excludePlatforms": [],
  "overrideReferences": true,
  "precompiledReferences": ["nunit.framework.dll"],
  "autoReferenced": false,
  "defineConstraints": ["UNITY_INCLUDE_TESTS"]
}
```

Use `script_create` to write the `.asmdef` file.

For **PlayMode** tests, use `"includePlatforms": []` (empty = all platforms) and add `"com.unity.modules.physics"` or other module references as needed.

### 4. Write the test file

Use `script_create` to create the test file. Follow this pattern:

```csharp
using NUnit.Framework;

namespace YourNamespace.Tests
{
    [TestFixture]
    public class YourClassTests
    {
        // Runs before each test
        [SetUp]
        public void SetUp()
        {
            // Initialize shared state
        }

        // Runs after each test
        [TearDown]
        public void TearDown()
        {
            // Clean up
        }

        [Test]
        public void MethodName_Scenario_ExpectedResult()
        {
            // Arrange
            var sut = new YourClass();

            // Act
            var result = sut.DoSomething();

            // Assert
            Assert.AreEqual(expected, result);
        }
    }
}
```

### 5. Test naming convention

Use `MethodName_Scenario_ExpectedResult`:
- `Parse_ValidInput_ReturnsExpectedValue`
- `Parse_NullInput_ThrowsArgumentException`
- `Calculate_NegativeNumber_ReturnsZero`

### 6. Common assertion patterns

```csharp
// Equality
Assert.AreEqual(expected, actual);
Assert.AreNotEqual(unexpected, actual);

// Boolean
Assert.IsTrue(condition);
Assert.IsFalse(condition);

// Null
Assert.IsNull(value);
Assert.IsNotNull(value);

// Exceptions
Assert.Throws<ArgumentException>(() => sut.BadMethod());
var ex = Assert.Throws<InvalidOperationException>(() => sut.Fail());
Assert.IsTrue(ex.Message.Contains("expected text"));

// Collections
Assert.AreEqual(3, list.Count);
Assert.Contains(item, list);
Assert.IsEmpty(collection);

// String
StringAssert.Contains("substring", fullString);
StringAssert.StartsWith("prefix", fullString);

// Async
var result = await asyncMethod();
Assert.ThrowsAsync<TimeoutException>(async () => await asyncMethod());

// Float comparison with tolerance
Assert.AreEqual(1.5f, value, 0.01f);
```

### 7. PlayMode-specific patterns

```csharp
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

[TestFixture]
public class PlayModeTests
{
    private GameObject _testObject;

    [SetUp]
    public void SetUp()
    {
        _testObject = new GameObject("TestObject");
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(_testObject);
    }

    [UnityTest]
    public IEnumerator MyComponent_AfterStart_InitializesCorrectly()
    {
        var component = _testObject.AddComponent<MyComponent>();
        yield return null; // Wait one frame for Start() to run

        Assert.IsTrue(component.IsInitialized);
    }

    [UnityTest]
    public IEnumerator Physics_Rigidbody_FallsDown()
    {
        var rb = _testObject.AddComponent<Rigidbody>();
        var startY = _testObject.transform.position.y;

        yield return new WaitForSeconds(0.5f);

        Assert.Less(_testObject.transform.position.y, startY);
    }
}
```

### 8. Verify

- `script_compile_check` — ensure no compile errors
- `test_list` — confirm the new tests appear
- `test_run_by_name` — run the new tests
- `test_get_results` — check results
- Fix any failures and re-run until all pass

## Tips

- Test one behavior per test method — don't bundle multiple assertions for unrelated things.
- Use `[SetUp]` / `[TearDown]` to avoid duplication across tests.
- For testing MCP tools (which are static methods), call them directly — no mocking needed.
- When testing code that uses `UnityEngine` types (Vector3, etc.), you can still use EditMode — only MonoBehaviour lifecycle requires PlayMode.
- Use `console_get_logs` with `logType: "Error"` after running tests to catch runtime errors.
