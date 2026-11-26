---
name: wire-input-system
description: Wire a MonoBehaviour to the new Input System — pick the right approach (code-gen wrapper, asset reference, or PlayerInput component) and avoid the hand-written-wrapper trap
---

Wire input into a MonoBehaviour using the new Input System. $ARGUMENTS

Companion to `setup-input-actions`, which inspects existing assets. This skill is about *consuming* an action asset from C# code.

## Three valid approaches — pick one, never invent a fourth

### 1. Code-gen wrapper class (recommended for fixed schemas)

Unity emits a `PlayerInputActions`-style C# class next to the .inputactions asset. Code reads `new PlayerInputActions()` and subscribes to typed callbacks.

```csharp
using UnityEngine;
using UnityEngine.InputSystem;

public class PlayerController : MonoBehaviour
{
    private PlayerInputActions actions;
    private void OnEnable()  { actions ??= new PlayerInputActions(); actions.Enable(); actions.Player.Jump.performed += OnJump; }
    private void OnDisable() { actions.Player.Jump.performed -= OnJump; actions.Disable(); }
    private void OnJump(InputAction.CallbackContext ctx) { /* ... */ }
}
```

**You MUST verify code-gen is enabled** before writing this code:
- `input_get_asset_info` returns a `codeGen.enabled` field.
- If false, call `input_enable_code_gen` first (sets the importer's wrapper-code flag and triggers reimport). The class then exists once Unity has compiled it, which `debug_wait_for_compilation` waits for.
- The `codeGen.className` and `codeGen.wrapperFilePath` fields tell you the exact class name to reference.

### 2. InputActionAsset reference (recommended for runtime-swappable mappings)

MonoBehaviour holds a `[SerializeField] InputActionAsset` and looks up maps/actions by name. No generated class needed.

```csharp
[SerializeField] private InputActionAsset inputActions;
private InputAction jumpAction;
private void Awake()    { jumpAction = inputActions.FindActionMap("Player").FindAction("Jump"); }
private void OnEnable() { jumpAction.performed += OnJump; jumpAction.Enable(); }
```

Wire the inspector field via `component_set_property` with the asset path as the value.

### 3. PlayerInput component (recommended for simple games with one player)

Add the `PlayerInput` MonoBehaviour to the GameObject, assign the .inputactions asset in its inspector, and bind action callbacks via SendMessage / UnityEvents / C# events.

## What NEVER to do

- **Do not hand-write a `PlayerInputActions.cs` file**, even with a `// GENERATED` header. Unity owns that file. If code-gen fails, surface the failure to the user; never fake the output.
- **Do not declare `public bool JumpPressed { get; private set; }` then write to it from another class.** Either expose a public setter, expose a `ConsumeJump()` method, or expose the underlying `InputAction` so consumers subscribe to events directly.
- **Do not mix approaches in one project unless intentional.** A single MonoBehaviour using the code-gen wrapper while a sibling uses a manual InputActionAsset reference will work, but it's a maintenance smell.

## When you're unsure which to pick

- Fixed input scheme, one player, simple game → **PlayerInput component**.
- Multiple consumers of the same action map across many MonoBehaviours, fixed scheme → **code-gen wrapper**.
- Mapping needs to swap at runtime (different control schemes, rebinding UI) → **InputActionAsset reference**.
