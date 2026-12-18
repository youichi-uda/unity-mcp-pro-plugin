# Changelog

Unity MCP Pro editor plugin. The MCP server is distributed separately (itch.io).

## [1.5.2] - 2026-12-18
Run live on Unity 2022.3.62f3 (Built-in), 6000.3.31f1 (URP 17.3), 6000.6.11f1 (URP 17.6) and the Unity 7 beta 7000.0.0b2 (URP 17.7), Windows.

### Fixed
- **Unity 2021.3 to 6000.5: many tools failed with "The requested operation caused a stack overflow".** `AssemblyCompat.GetAssemblies` called itself on those versions. `execute_editor_script` and `execute_game_script` always failed; `add_component` and `find_gameobjects` failed for your own script types; the Shader Graph, volume / post-processing, Cinemachine, Addressables, Localization, Splines, Animation Rigging, Visual Scripting, ECS / Netcode / XR info tools and others were affected too. Regression in 1.5.0, also in 1.5.1. Unity 6000.6 was not affected.
- Unity 2021.3 to 2022.3: the script that `create_platformer_controller` writes did not compile (`Rigidbody2D.linearVelocity` only exists from Unity 6), and that compile error stopped the whole project from compiling. The script now uses `velocity` before Unity 6.
- Unity 7 beta: the editor asked for consent to update the plugin's scripts (`GameObjectUtility.AreStaticEditorFlagsSet` is obsolete there).
- Unity 7 beta: `get_rig_info` failed when Animation Rigging is not installed. Rigging types are now matched by full name, because Unity 7 has its own `Unity.Animations.RigBuilder`.
- Unity 7 beta: no compile warnings from the plugin (obsolete Built-in Render Pipeline quality settings, Sprite Atlas V1, and the UAL0010 / UAL0013 static-field analyzers).

## [1.5.1] - 2026-12-09

### Fixed
- In a project without `com.unity.test-framework`, the plugin's tests in `Editor/Tests` failed to compile (hundreds of `CS0246` errors about `NUnit` / `TestFixture`), and the plugin did not load. The tests assembly now compiles only when the Test Framework package is installed (`versionDefines` → `UNITY_MCP_HAS_TESTFW` in `defineConstraints`). Found on macOS; not specific to macOS.

## [1.5.0] - 2026-11-28
Tested live on Unity 6000.6.11f1 (URP 17.6): 0 compile errors, 0 warnings.

### Fixed
- Shader Graph tools build graphs through Shader Graph's editor API. The hand-written JSON they produced before failed to import.
- `execute_editor_script` re-ran the first script on Unity 6000.6. Each call now compiles to a unique assembly name.
- Play Mode Game View captures (`get_game_screenshot`, `capture_frames`) were upside down on D3D, Metal and Vulkan.
- Unity 6000.6 warnings are gone: the assembly-loading analyzers UAC0005/0007/0020 and the obsolete `ImportPackage` are handled by `AssemblyCompat`.
- Code generators don't write uncompilable scripts:
  - ECS and Netcode generators require their package.
  - Inspector and drawer generators require the target type to exist.
  - Interaction input follows Active Input Handling.
- `run_tests` returns Test Runner results (EditMode directly; PlayMode via `get_test_report`).
- `save_scene` / `open_scene` no longer open a modal Save dialog on untitled scenes (`open_scene` gained `discard_unsaved`).
- Addressables tools find the package (wrong namespace before), and group entries are listed. Localization `create_string_table` no longer throws "Ambiguous match found".
- `play_scene` errors while compiling.
- Asset paths accept an `Assets/` prefix.
- `create_material` uses the pipeline's default shader.
- The weather particle material works in URP.
- `create_platformer_controller` gives a clear error on 3D objects.
- `create_canvas`: the EventSystem input module now follows Active Input Handling. It uses `InputSystemUIInputModule` when the new Input System is active, and swaps out `StandaloneInputModule` when the legacy Input Manager is disabled.
- `bake_navmesh` (Unity 6): adds a `NavMeshSurface` if the scene has none, and saves the baked NavMesh data as an asset next to the scene.
- Compiles on every Unity 2021.3+ patch: `FindObjectsByType` helpers fall back to `FindObjectsOfType` below 2022.3, and Unity 6000.5+ uses the sort-mode-free overloads.
- Server Setup window: detects the `server/` folder next to the plugin, adds a **Browse...** button, no longer deadlocks during `npm install`, uses `--omit=dev`, and uses a login shell on macOS/Linux.

## [1.4.0] - 2026-07-01
- Unity 6000.5 support (EntityId APIs, Roslyn discovery, response-file compiler arguments).
- Project handshake for multi-editor routing.
- No warnings on 6000.5.
