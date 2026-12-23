# Atrio

A first-person demo scene built on the Gameplay and Touch Input Building Blocks.

---

## Start here: run the setup tool

**Tools > Atrio > Apply Project Settings**

Do this once, right after importing, **before you open the scene**.

A `.unitypackage` carries assets, but it cannot carry Project Settings. Atrio
relies on several of them, so until you run the tool the demo will not look or
behave the way it should. These are the usual symptoms:

| What you see | What is missing |
|---|---|
| The scene is almost black | Default Mesh Buffer Target is not `Raw`, so the Surface Cache GI feature refuses to run |
| Heavy screen tearing | BatchRendererGroup Variants is not `Keep All`, so the GPU Resident Drawer stays off |
| Washed out, no bloom or color grading | The project is using the wrong URP asset and volume profile |
| Lower detail, no realtime reflections | The quality levels are the template's, not Atrio's |
| The character does not move | The project-wide Input Actions are not assigned |
| Pink or missing materials | No render pipeline is assigned in Graphics Settings |

The tool reports everything it did in the Console. Anything it could not apply
is listed under **Needs your attention** with instructions. It is safe to run
more than once — whatever is already correct is left alone.

### One thing the tool cannot do

If the Console says the Input System package is not active, open
**Edit > Project Settings > Player > Active Input Handling**, set it to
**Input System Package (New)**, let the Editor restart, then run the tool again.
Changing that setting requires a restart, so the tool cannot do it for you.

---

## Requirements

- Unity 6000.3 or newer
- Universal Render Pipeline — Atrio does not work with Built-in or HDRP
- Input System package

## What the tool changes

| Setting | Value |
|---|---|
| Layer 8 | `Player` |
| Rendering layers 6 and 7 | `FlashlightGeometry`, `NoSCGIContribution` |
| Quality levels | `Desktop_High`, `Desktop_Low`, `Mobile_High`, `Mobile_Low`, each with its URP asset |
| Default quality per platform | Standalone → `Desktop_Low`, Android / iOS → `Mobile_Low` |
| Graphics > Default Render Pipeline | `RPAsset_Mobile_High` |
| Graphics > URP Global Settings | `URPGlobalSettings_Common` |
| Graphics > Default Mesh Buffer Target | `Raw` |
| Graphics > BatchRendererGroup Variants | `Keep All` |
| Time > Fixed Timestep | 1/30 |
| Project-wide Input Actions | `AtrioFirstPersonControls` |
| Build Settings | `Atrio.unity` as the first scene |

It does not touch your company name, product name, build targets or shader
stripping settings.

## Third-party content

`Atrio-Packages/` contains the Gameplay and Touch Input Building Blocks by
Unity Technologies. Each one keeps its own `LICENSE.md`.

## Getting started

1. Run **Tools > Atrio > Apply Project Settings**
2. Open `Atrio/AtrioScenes/Atrio.unity`
3. Press Play
