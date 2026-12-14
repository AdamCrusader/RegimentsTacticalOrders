---
description: Standing architecture, Unity/Harmony safety, IMGUI 4K layout, and verification guardrails for RegimentsTacticalOrders and its standalone companion BepInEx mods.
---

# Regiments Mod Suite — Workspace Guardrails

## 1. Multi-Mod Architecture & Headless Testability
- **Zero Cross-DLL Coupling:** `RegimentsTacticalOrders.csproj` (v3.0.0) excludes `mods\**`. Companion plugins live under `mods/<ModName>/`, explicitly override `<Version>1.0.0</Version>` over `Directory.Build.props`, and share only pure-C# primitives (e.g., `Core/Primitives/Float2.cs`) via `<Compile Include="..." />`.
- **Pure-C# Core:** Keep solver/codec/scheduler/graph logic and `ModHotkeyRegistry` free of `UnityEngine.dll` runtime dependencies so `RegimentsModSuite.Tests.exe` runs 100% headlessly outside Unity.
- **Harmony Self-Check:** Every plugin must verify its expected Harmony hook count at startup (`SELF-CHECK PASS` / `SELF-CHECK FAIL`).

## 2. Unity & Harmony Pitfalls (Hard-Won Invariants)
- **Unity Object Lifetime:** NEVER use `(object)x != null` or `is object` on `UnityEngine.Object` subclasses inside `DontDestroyOnLoad` MonoBehaviours — it bypasses Unity's `m_CachedPtr` destruction check and throws `MissingReferenceException` on Battle #2+ (`PostPhaseMenu`, uGUI slots, `FadeGroup`). Always use Unity's overloaded `!= null` / `== null` and keep static source tests asserting zero `(object)` lifetime bypasses.
- **Zero Per-Frame Boxed Reflection:** Never call `FieldInfo.GetValue` / `SetValue` inside `Update()` or per-platoon hot loops; use compiled `AccessTools.FieldRefAccess<TInstance, TField>` delegates instead.
- **Modal & `Escape` Hygiene:** Gate every mod hotkey on `!InputStateController.active.isInputDisabled` (and `!GameController.active.isEndOfSession` for battle-only panels). Intercept `Escape` via `SessionMenuUserAction.ProcessEscape` (in-battle) or `ESCKeyListener.ListenForESC` (menus) so closing a mod overlay never opens the pause menu or exits a campaign screen.
- **C# Format Strings:** Use `:F1` (never C-style `:0.1f`) in C# interpolated strings and logs.

## 3. 4K / High-DPI IMGUI & HUD Layout
- **Virtual-1080p Scaling:** Scale IMGUI overlays with `Mathf.Clamp(Screen.height / 1080f, 0.5f, 2.5f)` and always restore `GUI.matrix` inside `try / finally`.
- **No Rotated-Matrix Line Drawing:** Never use `GUIUtility.RotateAroundPivot` to draw multi-edge graphs/lines inside scaled IMGUI rects (drifts/clips at 4K). Rasterize lines into a cached procedural `Texture2D` and destroy it on resize and `OnDestroy()`.
- **Vanilla HUD Clearance:** Keep mod overlays clear of top-left `Victory Points` + `MissionTasks`, top-center battle clock (`y < 76`), top-right Minimap + `SPEED` (`y < 420`), and bottom-right Command Panel.

## 4. Verification & Desktop Courtesy
- **Respect Desktop Focus:** Live Tier-1/Tier-2 runs launch `Regiments.exe` on the visible desktop. Never launch `Regiments.exe` if the user has paused game launches; fall back to headless Tier-0 (`python tools/verify_mod_autonomous.py --tier0-only`), offline `MainAssembly.dll` Harmony target reflection checks, and `scripts/build-release.ps1`.
- **Real Combat Proof:** Multi-mod Tier-2 sign-off requires an unpaused firefight (`events > 0`, real combat callouts/orders, and Battle #2 reload check) — never treat a paused `t=0.1s` menu check as full combat verification.
- **Zero-Cheat & Privacy:** Never inject temporary verification harnesses during Tier-2 playtests, never claim visual pass without inspecting fresh screenshots via `read_file`, and never push/publish or commit `decompiled/`, `vendor/`, `Release/`, or `build/` (repo is PRIVATE).
