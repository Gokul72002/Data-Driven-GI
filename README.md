# Data Driven GI - Still on Working 

A custom, event-driven, UV-free Global Illumination and localized color-bounce lighting system for **Unity 6.3 URP (Deferred Render Graph)** — engineered for both **PC/Editor responsiveness** and **Android/mobile GPUs**.

> **Roadmap:** Built toward precomputed lighting scenarios and smooth time-of-day blending for real-time-looking interiors without UV2 light baking.

---

## Features

### `InteriorGI` — Core Room Lighting
- **Event-Driven Deferred Render Graph** — Zero lightmap UVs; updates only when lights, volumes, or intersecting meshes move (`0 ms` idle cache cost when static).
- **Persistent Cached Shadow Atlas (up to 4K, `R16_UNorm`)** — Dynamic `8×8` multi-block allocator (`1×1`, `2×2`, `4×4`, `8×8`) with tile-local `Viewport` + `ScissorRect` clears and `GATHER_RED_TEXTURE2D` hierarchical bilinear PCF.
- **Custom Direct Lights**
  - `AreaRect` — Unreal-style single-sided shaping, barn doors, closest-point diffuse, representative-point GGX specular.
  - `Spot` & `Point` — Smooth cone/cubemap lighting with range-independent world-space shadow bias.
  - `Directional` (Sun/Moon) — `VolumeAnchored` & texel-snapped `CameraSnapped` orthographic framing, contact-hardening PCSS, and optional short-range Screen-Space Contact Shadows (SSCS).
- **RSM Bounce & 3D L0/L1 SH Room Volumes** — 32×32 3-MRT Reflective Shadow Maps (`Flux`, `Normal`, `WorldPos`) injected into 3D spherical-harmonics volumes with C1 cubic lookup and Geomerics non-negative SH evaluation.
- **Edge-Detected Smooth AO** — Concave crease detection + 12×2 hemisphere AO with corner-ray eye-depth reconstruction, separable bilateral blur, and multi-bounce colored AO.

### `SurfaceBounceGI` — Localized Real-Time Bounce
- **Volume-Scoped Color Bleeding** — Captures the real lit scene (Unity Lights, `InteriorGILight`, shadows, emissive) inside placed boxes with zero cost outside.
- **Parallel GPU SH Integration** — `[numthreads(8,8,1)]` `groupshared` tree reduction with adaptive DDGI temporal blending and dual-buffer raw/diffused SH.
- **Camera-First Smart Updates** — Prioritizes visible frustum probes first with time-sliced bursts and sleeps at `0 ms` when static.
- **Near-Camera High-Detail Bounce** — Distance-gated deterministic 12-tap screen-space color bounce over half-res `B10G11R11` color snapshots.

### Editor Tooling
- **Master Control Window** (`Tools > Interior GI > Master Control`) — Lists all URP `UniversalRendererData` assets, one-click feature assignment/fixes, live settings sliders, scene light/volume management, and `.unitypackage` export.
- **Interactive Scene Gizmos** — Unity-style light handles and `AsyncGPUReadback` colored probe spheres with directional L1 arrows.

---

## Requirements
- **Unity:** `6000.3.14f1` (Unity 6.3 LTS) or compatible Unity 6.x
- **Render Pipeline:** URP `17.3+` with **Deferred** rendering path and **Accurate GBuffer Normals** enabled
- **Color Space:** Linear HDR
- **Graphics APIs:** DX12, Vulkan, Metal, Android GLES 3.1+

---

## Folder Structure
```text
Assets/
└── Data Driven GI/
    ├── InteriorGI/
    │   ├── Editor/     # Master Control, AutoSetup, MenuItems, Gizmo Editors
    │   ├── Runtime/    # Renderer Feature, Manager, Lights, Room Volumes, Occluder
    │   └── Shaders/    # Composite, EdgeAO, ShadowAndRSM, VolumeBake compute
    └── SurfaceBounceGI/
        ├── Editor/     # AutoSetup, MenuItems, Volume Editor
        ├── Runtime/    # Renderer Feature, Bounce Volume
        └── Shaders/    # Composite, Integrate compute
```

---

## Quick Start
1. Open **`Tools > Interior GI > Master Control`**.
2. Click **Auto-Fix All** to configure Deferred mode, Accurate GBuffer Normals, and assign both `InteriorGIRendererFeature` and `SurfaceBounceRendererFeature`.
3. Add a room volume via **`GameObject > Light > Interior GI > Room Irradiance Volume`**.
4. Add lights via **`GameObject > Light > Interior GI > ...`** (`Area Rect`, `Spot`, `Point`, or change Light Type to `Directional` for Sun/Moon).
5. Optionally add localized color bleeding via **`GameObject > Light > Surface Bounce GI > Surface Bounce Volume`**.

---

## Roadmap
- [x] Event-driven 4K `R16_UNorm` cached shadow atlas & `GATHER_RED_TEXTURE2D` PCF
- [x] `AreaRect` / `Spot` / `Point` lights + 3D L0/L1 SH room volumes + EdgeAO
- [x] Standalone `SurfaceBounceGI` with camera-first real-time updates & near-camera detail
- [x] Directional Sun/Moon ortho shadows, PCSS, and short-range SSCS
- [ ] Orthographic Sun RSM bounce, editor creation menu & Master Control controls
- [ ] Precomputed lighting scenarios & smooth time-of-day blending
