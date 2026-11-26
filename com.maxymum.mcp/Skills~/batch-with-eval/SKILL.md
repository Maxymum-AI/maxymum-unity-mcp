---
name: batch-with-eval
description: Use `script_evaluate` to run multi-step Unity workflows as one atomic C# snippet instead of chaining many tool calls
---

When a Unity task involves **3+ dependent mutations**, prefer one `script_evaluate` call over a chain of individual tool calls. $ARGUMENTS

## When this applies

Trigger this approach when you find yourself planning something like:

- Create a GameObject → add a component → configure it → set transform → repeat N times
- Iterate a set of objects → apply the same tweak to each
- Build a hierarchy of objects with interdependent references
- Compute something from scene state and then mutate based on the result

If your plan is **2 or fewer** tool calls, just use the individual tools — the overhead isn't worth it. If it's **3+ dependent steps**, read on.

## Why eval wins for multi-step work

- **One approval prompt** instead of N — `script_evaluate` is approval-gated once, covers the whole snippet.
- **One Undo group** — the whole snippet is wrapped in `Undo.IncrementCurrentGroup()`. A single Ctrl-Z reverts everything. On exception the group is auto-reverted.
- **One roundtrip** — no HTTP + main-thread queue hop per step.
- **Can use intermediate values** — compute, store in a local variable, use later. Tool chains can't do this.
- **Can loop / branch** — much cleaner than orchestrating through Claude's output layer.

## Template patterns

### Create-and-configure a single object

```csharp
var go = new GameObject("Enemy");
Undo.RegisterCreatedObjectUndo(go, "Create Enemy");
var rb = Undo.AddComponent<Rigidbody>(go);
rb.mass = 2f;
rb.useGravity = true;
go.transform.position = new Vector3(0, 5, 0);
return go.name;
```

### Build a hierarchy

```csharp
var root = new GameObject("Squad");
Undo.RegisterCreatedObjectUndo(root, "Create Squad");

for (int i = 0; i < 5; i++)
{
    var child = GameObject.CreatePrimitive(PrimitiveType.Capsule);
    Undo.RegisterCreatedObjectUndo(child, "Create Squad member");
    child.name = $"Member_{i}";
    Undo.SetTransformParent(child.transform, root.transform, "Parent to Squad");
    child.transform.localPosition = new Vector3(i * 2, 0, 0);
}

return $"Created squad with 5 members";
```

### Iterate and mutate existing objects

```csharp
var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
int count = 0;
foreach (var go in scene.GetRootGameObjects())
{
    if (go.CompareTag("Enemy"))
    {
        Undo.RecordObject(go.transform, "Scale enemy");
        go.transform.localScale *= 1.5f;
        count++;
    }
}
return $"Scaled {count} enemies";
```

### Edit a SerializedProperty on many components

```csharp
var scripts = UnityEngine.Object.FindObjectsByType<MyScript>(FindObjectsSortMode.None);
foreach (var s in scripts)
{
    var so = new UnityEditor.SerializedObject(s);
    so.FindProperty("_health").intValue = 100;
    so.ApplyModifiedProperties();
}
return $"Patched {scripts.Length} instances";
```

### Compute-then-mutate

```csharp
// Read state first
var renderer = GameObject.Find("Player")?.GetComponent<Renderer>();
if (renderer == null) return "no player renderer found";

// Derive new value
var currentColor = renderer.sharedMaterial.color;
var newColor = Color.Lerp(currentColor, Color.red, 0.5f);

// Apply
Undo.RecordObject(renderer.sharedMaterial, "Tint material");
renderer.sharedMaterial.color = newColor;
return $"tinted to {newColor}";
```

## Undo discipline inside eval

`script_evaluate` already calls `Undo.IncrementCurrentGroup()` around your snippet, so you don't need a top-level group. But **inside** the snippet you still need to register individual mutations:

- `Undo.RegisterCreatedObjectUndo(obj, "name")` — right after `new GameObject()` or `GameObject.CreatePrimitive()`
- `Undo.AddComponent<T>(go)` — instead of `go.AddComponent<T>()`
- `Undo.RecordObject(obj, "name")` — **before** changing a serialized field on an existing object
- `Undo.SetTransformParent(t, parent, "name")` — instead of `t.SetParent(parent)`
- `Undo.DestroyObjectImmediate(obj)` — instead of `UnityEngine.Object.DestroyImmediate(obj)`

If you skip these, the mutation still happens but won't undo cleanly. Exception-rollback uses `Undo.PerformUndo()` on the group, which only reverts things registered with Undo.

## When NOT to use eval

- **Single tool call** — obviously, just use the tool.
- **Two tool calls with no shared state** — chaining is fine, no win from eval.
- **Pure file-system operations** (asset_delete, checkpoint_restore, etc.) — those have their own approval/undo semantics and are purpose-built.
- **Anything that needs to wait on events** (compilation, play-mode transitions, test runs) — use `debug_wait_for_*` tools; eval is synchronous.
- **Things the user explicitly wants to approve step-by-step** — one approval per step is intentional in that case.

## Return value

- `return <expression>;` — the expression is captured and surfaced in the result's `result` field.
- Return a `string` with a short summary of what changed (see templates).
- `Debug.Log(...)` output is also captured in the `output` field — use for per-step tracing during long loops.

## Pitfalls

- **Don't forget `Undo.RecordObject` before mutating**. Missing it doesn't throw — it just silently breaks undo.
- **`sharedMaterial` edits affect the asset**, not just the instance. Use `material` (instance-material) in play mode, or dup the material first if you want a per-instance tweak.
- **`EditorSceneManager.MarkSceneDirty(scene)`** after scene-object mutations if Unity doesn't auto-mark the scene dirty (usually it does, but if not, the save button won't light up).
- **`AssetDatabase.SaveAssets()`** if you modified an asset and want the change to persist immediately.
- **Don't create long-running loops** — eval is synchronous on the main thread. 1000 iterations is fine; 1_000_000 will freeze the editor.
