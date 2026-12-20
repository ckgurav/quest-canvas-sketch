# CanvasTrace — Meta Quest 3S Physical Canvas Sketch Projector

[![License: MIT](https://img.shields.io/badge/License-MIT-cyan.svg)](LICENSE)
[![Platform: Meta Quest 3 / 3S](https://img.shields.io/badge/Meta%20Quest-3%20%7C%203S-0081FB)](https://www.meta.com/quest/)
[![Engine: Unity 6 LTS](https://img.shields.io/badge/Unity-6.3%20LTS-000000)](https://unity.com/)

**CanvasTrace** is an open-source Mixed-Reality baseline sketch assistant for painters working on physical stretched canvas, panels, or paper (on the floor, table, or easel) using a **Meta Quest 3S** or **Quest 3**.

Upload any reference photo, strip away texture noise into razor-thin structural contour lines, project it in full-color Passthrough onto your physical canvas, world-lock it, and sketch freely with a real graphite pencil.

---

## Key Features

- **Razor-Hairline Contour Extraction (`0.15–0.65 px`)**
  - Separable Gaussian noise smoothing + strict Non-Maximum Suppression Sobel (**Clean Contours**) and **Artist Pencil (XDoG)** modes.
  - Sub-pixel GPU ridge sharpening (`SketchContourOverlay.shader`) eliminates VR bilinear texture blooming so projected lines never hide your real pencil tip.
  - Screen-space `fwidth` 1-pixel canvas border and proportion grids (`Rule of Thirds 3×3`, `Quarters 4×4`).
- **Companion Web Studio + Automatic Wi-Fi Sync (`companion-studio/`)**
  - Zero-dependency Node.js web studio accessible from your laptop or phone browser.
  - Interactive **Touch-up Eraser** brush, speckle dust cleanup, canvas aspect presets (`16×20"`, `18×24"`, `24×36"`, `1:1`), and surface simulation.
  - VPN-safe Wi-Fi subnet beacon (`UDP 41234` + `HTTP 8787`) + automatic `/24` Quest subnet scanner + optional USB-C ADB push fallback.
- **Floor-First & Free 6DoF Canvas Placement (`CanvasSurfaceMapper.cs`)**
  - **1-Hand Grip**: Slide smoothly across a flat floor plane (default) or toggle **Free 3D Tilt** for upright easels and walls.
  - **2-Hand Grip Pinch**: Pull both hands apart/together to resize and twist to rotate directly over your physical canvas.
  - **3-Corner Touch Snap**: Touch your Right Controller tip to the Top-Left, Top-Right, and Bottom-Left corners of your physical canvas to snap to exact dimensions and tilt.
- **Dual-Mode Spatial Lock & Live Moving-Canvas Tracking (`CanvasLockController.cs`)**
  - **Room / Floor Lock (`OVRSpatialAnchor`)**: Walk, kneel, or lean 2 cm from your canvas with zero drift. Includes **2-Tap Instant Recalibration** (`Right Grip + Trigger` on Top-Left & Top-Right corners) if your canvas gets bumped.
  - **Moving-Canvas Live Tracker**: Rest your idle Left Controller on the edge of your canvas/board — sliding or rotating the physical canvas moves the projected sketch with it in real time.
- **1-Click + 1-Gesture Pure Passthrough Peek**
  - Instantly hide 100% of the sketch overlay to inspect what you have already drawn on the real canvas, then toggle it right back:
    - **One Click**: Tap **`[A]`**, click either **Thumbstick (`L3`/`R3`)**, or click the top **Pure Passthrough** button.
    - **One Bare-Hand Gesture (Pencil-Safe)**: Pinch **Thumb + Index** (or **Thumb + Middle**) on your **free Left Hand** for `0.2s` without putting down your pencil.

---

## Repository Structure

```text
quest-canvas-sketch/
├── companion-studio/                 # Zero-dependency Node.js Sketch Prep Studio & Wi-Fi Sync Server
│   ├── server.js                     # HTTP API (port 8787) + UDP LAN Beacon (port 41234)
│   └── public/
│       ├── index.html                # Studio web interface
│       ├── sketch-engine.js          # Clean Contour (NMS Sobel) & XDoG hairline processor
│       ├── app.js                    # Interactive preview, touch-up eraser, & Quest queue
│       └── styles.css
└── unity-quest-app/                  # Native Meta Quest 3 / 3S Unity 6 LTS Project
    ├── Assets/
    │   ├── Shaders/
    │   │   └── SketchContourOverlay.shader
    │   ├── Scripts/
    │   │   ├── Core/
    │   │   │   ├── CanvasSurfaceMapper.cs
    │   │   │   ├── CanvasLockController.cs
    │   │   │   └── QuestLocalImageLoader.cs
    │   │   ├── Networking/
    │   │   │   └── CompanionSyncClient.cs
    │   │   └── UI/
    │   │       ├── CanvasTraceAppManager.cs
    │   │       └── QuestLaserUIInteractor.cs
    │   ├── Editor/
    │   │   ├── CanvasTraceSceneBuilder.cs
    │   │   └── CanvasTraceSetupWindow.cs
    │   └── Plugins/Android/
    │       └── AndroidManifest.xml
    └── Packages/
        └── manifest.json
```

---

## Quick Start

### 1. Start the Companion Sketch Studio
Requires **Node.js 18+** (zero external npm packages needed):

```bash
cd companion-studio
npm start
```

Open `http://localhost:8787` on your computer (or the printed `http://192.168.x.x:8787` Wi-Fi URL on your phone/tablet), upload a reference photo, adjust **Noise Smoothing** and **Line Thickness (`0.25–0.65 px Hairline`)**, erase any unwanted background lines, and click **Send to Meta Quest 3S**.

### 2. Build & Install the Meta Quest 3S APK
1. Install **Unity Hub** and **Unity 6.3 LTS (`6000.3.x`)** with the **Android Build Support** module (`OpenJDK` + `Android SDK & NDK Tools`).
2. Enable **Developer Mode** on your Meta Quest 3 / 3S in the Meta Horizon mobile app.
3. Open `unity-quest-app` in Unity. The **`CanvasTrace Quest 3S`** Builder Window opens automatically (or via **`CanvasTrace → Open Setup & Build Window`**):
   - Click **`1. Ensure Android + Oculus XR + HTTP Wi-Fi Unlocked`**
   - Plug in your Quest 3S via USB-C (approve *Allow USB Debugging* inside the headset)
   - Click **`3. ONE-CLICK: Rebuild v2 Scene + Build & Install onto Quest 3S`**

---

## Quest 3S Controls Cheat Sheet

| Action | Control / Gesture |
| :--- | :--- |
| **Slide / Move Sketch** | Hold **Left Grip** or **Right Grip** (1 hand) |
| **Resize & Rotate Sketch** | Hold **Both Left + Right Grips** and pinch/twist hands |
| **Snap Flat onto Floor** | Press **`[X]`** (Left Controller) or click **Place Flat on Floor** |
| **Summon Floating UI Menu** | Press **`[Y]`** (Left Controller) or drag the top **Grab Bar** |
| **Pure Passthrough (Peek Drawing)** | Tap **`[A]`**, click **L3/R3 Stick**, or **Pinch Free Left Hand** |
| **Unlock Canvas** | Hold **`[B]`** or **`[Y]`** for `1.6s` |
| **Quick 2-Tap Recalibrate (While Locked)** | Hold **Right Grip** + tap **Trigger** on Top-Left then Top-Right canvas corners |

---

## License

Released under the [MIT License](LICENSE).
