---
name: rigidbody-character-controller
description: Reference patterns for Rigidbody-based character / FPS controllers — avoid the common bugs (drag on Y, ApplyMovement clobbering ApplyDrag, private-setter-cross-class, body-vs-camera rotation confusion)
---

Build or review a Rigidbody-based character controller using physics-based movement. $ARGUMENTS

This skill covers the common pitfalls. For overall scene/GameObject setup use `setup-scene`; for the input side use `wire-input-system`.

## Layout decisions to make first

- **Root GameObject** owns the Rigidbody + CapsuleCollider + character-movement script. `Rigidbody.constraints = FreezeRotation` so the body doesn't tip over from collisions.
- **Camera child** owns the camera + look script. Sits at head height (e.g. local Y = 0.6 for a 1.8m capsule).
- **Yaw vs pitch**: body rotates on Y (yaw), camera rotates on X (pitch). Do not yaw the camera and do not pitch the body — mixing them breaks aiming and ground-relative movement.

## Movement — the four patterns that bite

### 1. Apply drag only to horizontal velocity

❌ Wrong (kills gravity):
```csharp
rb.velocity *= 1f / (1f + drag * Time.fixedDeltaTime);
```

✅ Right:
```csharp
var v = rb.velocity;
var horiz = new Vector3(v.x, 0, v.z) * (1f / (1f + drag * Time.fixedDeltaTime));
rb.velocity = new Vector3(horiz.x, v.y, horiz.z);
```

### 2. Don't both clobber AND apply drag

If you assign horizontal velocity from input every FixedUpdate, drag-as-multiplier is a no-op. Pick one:
- **Direct-control style**: `rb.velocity = new Vector3(input.x * speed, rb.velocity.y, input.z * speed)`. No drag needed; release input → instantly stops.
- **Force/impulse style**: `rb.AddForce(input * accel, ForceMode.Acceleration)`. Drag now does something — release input and friction-style drag carries the player to a stop.

### 3. Jump consume — design the API right

❌ Wrong (compiler error CS0272):
```csharp
public bool JumpPressed { get; private set; }   // input provider
// ... in another class:
inputProvider.JumpPressed = false;               // CS0272: setter is private
```

✅ Right (method-based consume):
```csharp
public bool JumpPressed { get; private set; }
public bool ConsumeJump() { var was = JumpPressed; JumpPressed = false; return was; }
// ... in another class:
if (inputProvider.ConsumeJump() && isGrounded) { Jump(); }
```

### 4. Ground check — distance-from-collider, not from origin

`Physics.Raycast(transform.position, Vector3.down, 0.2f)` from the capsule's origin shoots inside the collider. Either:
- Cast from the capsule's bottom: `Physics.Raycast(transform.position + capsule.center - Vector3.up * (capsule.height / 2 - 0.05f), Vector3.down, 0.1f)`
- Or use `Physics.CheckSphere` at the foot position
- Always set `QueryTriggerInteraction.Ignore` so trigger volumes don't count as ground
- Use a layer mask that excludes the player's own layer

## Look — yaw on body, pitch on camera

```csharp
// FixedUpdate or Update, depending on input rate:
body.Rotate(Vector3.up * lookDelta.x * sensitivity);    // yaw → body
pitch = Mathf.Clamp(pitch - lookDelta.y * sensitivity, -89f, 89f);
camera.transform.localEulerAngles = new Vector3(pitch, 0, 0);
```

- Lock cursor in `Start()`: `Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false;`
- Restore in `OnDisable()` and `OnApplicationFocus(false)`.
- If using New Input System's mouse delta, the raw value is already framerate-independent — do *not* multiply by `Time.deltaTime`. (Doing so silently makes the controller slower at higher framerates.)

## Verification

Don't declare the controller "done" from a static screenshot. Required checks:

1. **Enter play mode**: `editor_play`.
2. **Read logs after a few seconds**: `console_get_logs` — any NullReference / division-by-zero / "no Rigidbody found" surfaces here.
3. **Test each axis**:
   - WASD → does the body translate in the camera-relative forward / right?
   - Mouse → does yaw stay on the body and pitch stay on the camera?
   - Jump → does the player leave the ground and fall back down?
   - Sprint → is the modifier actually applied?
4. **Edge cases**:
   - Walk into a wall — does velocity zero out cleanly, or does the player stick?
   - Walk off a ledge — does grounded go false, gravity take over, drag stay zero in the air?
   - Jump while sprinting — does horizontal momentum carry?

If you cannot run play mode (CI, build server) say so explicitly — do not pretend a static screenshot confirms behavior.
