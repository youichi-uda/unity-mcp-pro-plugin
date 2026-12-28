# Changelog

Unity MCP Pro editor plugin. The MCP server is distributed separately (itch.io).

## [1.5.5]

Two gaps in the check of generated scripts, listed under Known limits of 1.5.4, and the first one also for DLLs: the answer said "success", and then Unity stopped compiling every script of the project. Reproduced and fixed in live editors on Windows, Unity 2022.3.62f3 and 6000.3.31f1. The server is the same as in 1.5.4 except for its version number.

### Fixed
- Tools that generate scripts, such as `create_custom_inspector` and `create_property_drawer`, now refuse a script that uses a type from a package with **Auto Referenced** switched off, when the script is not below an assembly definition. The same goes for a DLL with **Auto Reference** switched off in its import settings. That includes a type the script only gets from another class, such as the result of a method behind a button. Unity does not let such a script use them. Switch the setting on, or give a `script_path` in a folder with an assembly definition that references the package or the DLL.
- Several scripts created in quick succession, as in one `batch_execute`, no longer get the same class name when the first script has quoted braces in an interpolated string, braces inside `#if`, or a delegate or namespace with that name.
- `create_canvas` and the other UI tools answered "Method not found" in a project without the Unity UI package (`com.unity.ugui`), and the Timeline tools did so without `com.unity.timeline`. They now name the package to install.
- When a shader has no property of the given name, `create_material` and `set_material_property` say which one was probably meant (`color`: "Did you mean '_Color'?") or list those the shader has. Before, they pointed to a tool that needs a finished material.
- The setup window and the guides asked for Node.js 18 or later. The server needs 20 or later.

### Known limits
- The limits of 1.5.4 still apply, except the two above.

## [1.5.4] - 2026-12-27

A second pass over the same problem as 1.5.3: tools that answered "success" but did nothing, did only part of it, or did something else. **Update the plugin and the server together.** Checked in live editors on Windows, Unity 6000.3.31f1 (URP) and 2022.3.62f3 (Built-in); what was not checked is under Known limits.

### Security
- The server now refuses connections from web pages.

### Fixed: the connection
- Unity froze when an MCP server stopped reading while Unity sent it large answers, for as long as that lasted. Unity now goes on. It drops a server that takes nothing for 10 seconds or lets more than 64 MB pile up, and connects again when the server answers. Other sessions are not affected. A command that still waits when its session has ended is not run, and is not reported as done.
- The server ends when its AI app closes. Before, it could stay behind and keep its port, and after five of them no new session could reach Unity.
- When all ports are in use, the tools say so instead of "Unity editor is not connected", and work again once a port is free.

### Fixed: scripts that stop your project from compiling
- Tools that generate scripts now compile the script before they write it. If the check finds an error in it, nothing is written and you get the compiler message (two cases it misses are under Known limits). This covers names such as `TakeDamage.cs` with a `TakeDamage` method inside, window titles such as `2D Tool`, and labels with quotes.
- Below an assembly definition that check uses the references of that assembly. Before, a script without a needed reference (the Input System, or the engine with **No Engine References**) was written anyway.
- The character, FPS, TPS and platformer controllers, `create_network_behaviour` and the ECS system and authoring tools refuse a class name that the project already has.
- `create_custom_inspector` lists the fields that Unity really saves, those behind `[field: SerializeField]` properties too, and refuses a list of lists. `create_editor_window` draws `enum_field`, and `create_scriptable_wizard` writes default values that fit the type. `create_property_drawer` with `multi_line` shows only the `fields` you ask for.
- Editor scripts below an assembly definition of the game give a warning, also in a folder named Editor: they stop the build.
- Unity 2022.3 could hang when several scripts were created one after the other. A new script now waits until Unity has finished compiling; the answer says so.
- `create_custom_inspector`, `create_editor_window`, `create_property_drawer` and `create_scriptable_wizard` put the script in `Assets` when `script_path` lacks it. Before, it was written next to the `Assets` folder, where Unity never sees it.
- On systems that write numbers as `0,5`, tools read `0.025` as something else and generated code that did not compile.

### Fixed: generated gameplay scripts
- AI agent: walls block its view, and it no longer skips waypoints while its path is being calculated.
- Platformer: turning around keeps the scale of the character, and its own collider no longer counts as ground.
- Spawner and object pool: destroyed objects no longer count as active. The interaction script finds 2D colliders too.
- `create_waypoint_system` accepts all color names of your Unity version.

### Fixed: the scene
- `add_gameobject` made an empty object for a type it did not know. It now makes `Point Light`, `Spot Light`, `Directional Light` and objects with a component such as `Camera`, and refuses the rest. In Play Mode the parent and the position are set before the component's `Awake` runs.
- `duplicate_gameobject` keeps the link to the prefab. `move_gameobject` refuses what a prefab does not allow, and `sibling_index` can be undone (at the top of the scene not on Unity 2021.3 and early 2022.3 releases; the answer says so).
- `find_gameobjects` finds inactive objects by tag, and says when there are more results than it lists. In Play Mode it also finds `DontDestroyOnLoad` objects; when a scene has an object of the same name, their path starts with `DontDestroyOnLoad:/`.
- `batch_set_static` cleared all flags when one was misspelled.
- Rotations with four numbers are read as a quaternion, or refused where only Euler angles fit. Colors such as `255,0,0` are refused with a hint instead of glowing white.
- `play_scene` and the test tools say when they saved your scene first.

### Fixed: scripts, console and UI
- `edit_script` keeps the text encoding of the file and reports `places_changed` and the numbers of the search texts it did not find. An edit that changes nothing is refused.
- `get_console_logs` finds errors that have many log lines after them. A refused MCP command no longer counts as an error of your project.
- `click_button_by_text` and `find_ui_elements` find TextMesh Pro labels, and say when a button is not interactable or the game is not playing.
- `execute_editor_script` returns what is in a list or dictionary instead of the name of its type, and compiler messages are in English on every system (on a Japanese Windows they were unreadable).
- `call_method` starts coroutines, refuses them before the call when they can't run, and marks the scene as changed when it runs in the editor.
- Watches and test results survive the script reload when Play Mode starts. A single axis such as `position.y` can be watched.

### Fixed: project, build and packages
- `set_build_scenes` refuses scenes that do not exist and lists each one once. Build targets are names; a number, or two names in one text, is refused.
- `import_unitypackage` refuses damaged packages and names the files and import settings it replaces. Its answer says that the import has started, because Unity finishes it later.
- `search_in_files` accepts extensions with or without a dot, and says which files it could not read.
- Texture, draw call, mesh and unused asset checks found too little or named the wrong things. Addressables count as used wherever their settings are. Profiler tools report batches, and deep profiling is switched off again after a recording.
- Addressables: `get_addressable_info` and `analyze_addressables` work when the file of a group is gone. New groups are included in the build, and `analyze_addressables` finds what is packed into several bundles. Localization: `create_string_table` makes one table for each locale.
- `get_network_info` no longer takes your own `NetworkManager` class for Netcode. `add_xr_interactable` warns when a socket has no active trigger collider.
- Visual Scripting: `node_id` can be used in `connect_script_nodes`.

### Fixed: materials, lighting and what you see
- `assign_material` refuses a slot that does not exist, and names the slots that are still empty. Emission and other options of `create_material` and `set_material_property` take effect. `set_shader_property` changes the default of a property that exists instead of adding it again.
- `bake_lighting` says how the bake went (`status`). Lighting tools mark the scene as changed, and presets can be undone.
- `create_shader`, `create_material`, `create_prefab` and the other tools that make an asset file put it in `Assets` when the path lacks it, and refuse a place outside `Assets`, or one that Unity ignores (`Samples~`), before they write anything. Script tools do the same. `create_shader` says when Unity did not load the shader. In Shader Graph, choosing a built-in texture default such as `Black` takes the old image out.
- `align_scene_view`: front and back were swapped. `set_scene_view_camera` and `frame_object` move the camera to the exact place, and `instant` works.
- Screenshots keep the shape of the Game view, and `compare_screenshots` refuses pictures of different sizes.
- `add_ui_element` uses Unity's standard pictures, so new buttons and panels look like the ones from the menu, and it can make scrollbars and empty objects. Padding and alignment in `add_ui_layout` and `set_ui_text` work.

### Fixed: physics, animation, audio and terrain
- `add_collider` says which colliders were there before, and makes a mesh collider convex when it is a trigger. `raycast_test` sees objects that were just moved, and it, `set_collision_matrix` and `get_physics_layers` work with 2D physics too.
- `create_animation_clip` keeps the length you ask for, and `create_blend_tree` can make Direct trees. Timeline tools refuse a call that would change nothing, and list what a track is really bound to.
- `set_audio_mixer_param` saves the value in the mixer. `set_terrain_heightmap` no longer flattens the terrain when the mode is missing, and no longer raises the middle of the terrain when the center you give is outside it. `bake_navmesh` names each surface that found no floor.
- `create_sprite_atlas` names sources that do not exist. `setup_ik` and `add_rig_constraint` add the rig to the Rig Builder, and say when its layer is switched off there. Volume tools warn when Post Processing is off on the camera.

### Changed: some calls that used to go through now return an error
- `add_gameobject` with an unknown type, `batch_set_static` with an unknown flag, build scenes that do not exist, and scripts that would not compile, or whose class name is taken.
- `create_string_table` for a table that exists. `create_network_behaviour` with a `string` variable, which Netcode can't send; use `FixedString64Bytes`.
- `move_gameobject` for parts of a prefab instance, `click_button_by_text` for a button that is inactive or cannot be pressed, and `play_scene` while scripts have compile errors.
- `create_shader_graph` in a project that uses HDRP, also when the URP package is installed. `add_timeline_clip` with a start below 0 or a duration of 0.
- Unknown shader types, UI element types, alignments and constraints. They were ignored, or something else was made.

### Known limits
- The changes for Netcode, XR and ECS follow the packages' documentation. They have not been run with those packages installed. The waypoint fix of the AI agent was not run with a baked NavMesh.
- HDRP, and packing a sprite atlas on Unity 2022.3, were not checked in this version.
- Simulated keyboard and mouse input was not run in a live editor for this version, and it was not run on macOS or Linux.
- We could not test Unity 2021.3 and 2022.1.
- Servers of 1.5.3 or older that are still running when you update keep their ports. Restart the computer once after the update.
- Unity 2022.3 can stop compiling when a script file changes while it compiles, for example when you save in your code editor at that moment. The Console then repeats `TaskCanceledException`. Restart Unity; your files are kept. Tools of this plugin now wait, so they no longer cause it.
- The check of generated scripts misses one case: a script in `Assets` without an assembly definition that uses a type from a package in your own `Packages` folder whose assembly definition has **Auto Referenced** switched off. The answer says the script was created, but Unity then shows a compile error in the Console. Look there, or call `get_compilation_errors`, after creating such a script. To use the type, switch **Auto Referenced** on, or give the script's folder an assembly definition that references the package.
- Two scripts created in one `batch_execute` can get the same class name when the first contains an interpolated string with a quoted brace inside, such as `$"{s.StartsWith("{")}"`.
- Undo covers scene edits, not files. Files written by a tool stay after an undo.

## [1.5.3] - 2026-12-24

A pass over all 276 tools for answers that said "done" when it was not, and for tools that quietly replaced or removed your work. **Update the plugin and the server together.** Checked in live editors on Windows, Unity 6000.3.31f1 (URP) and 2022.3.62f3 (Built-in); what was not checked is under Known limits.

### Fixed: your work could be lost
- `create_scene` threw away unsaved changes in the open scene, and replaced an existing scene file with an empty one. `create_script`, `create_prefab`, `create_material` and about 30 other `create_*` tools replaced existing files too. They now refuse and name the file; pass `overwrite: true` to replace it.
- `batch_execute` and `perform_undo` undid more than their own work. Each command is now its own undo step.
- Post-processing and localization edits could go to a copy that was never saved.
- Leaving out an argument no longer resets the current value (2D physics, Addressables groups, LOD groups and others).
- Changes made in Play Mode are lost when you stop. The answer now says so.

### Fixed: the wrong object, or no change at all
- With several objects of the same name, tools silently used the first one. They now refuse and list the candidates, such as `/Enemies/Enemy[2]`.
- `add_component` ignored most `properties`. `update_component` said "Updated" for object references, layer masks, arrays, vectors and enums that were not set. Values are now set, or you get an error with the valid names.
- With two Unity projects open, commands could go to either one. The server now stays with one project and tells you when it changes.
- `add_gameobject` takes positions as `{x, y, z}` or a list as well as `"1,2,3"`.
- Unknown arguments are reported with the list of valid ones. Text or an empty string where a number is expected is an error instead of a silent default.
- Cinemachine 3, Animation Rigging, Netcode, XR, Localization and Visual Scripting tools set fields that do not exist in current package versions.

### Fixed: tests that did not test
- `run_test_scenario` did not run its `action` steps. `simulate_sequence`, `wait_for_node` and `monitor_properties` froze the game while they waited, so nothing happened in it.
- `run_playthrough` and `run_benchmark` could finish with no result and leave Play Mode running.
- `simulate_key` and `simulate_mouse` sent real input to whatever window was in front. They now refuse unless the game is playing and, on Windows, Unity is in front.

### Fixed: scripts that break the compile
- Generated scripts could clash with a type you already have, or miss a namespace, which stopped the whole project from compiling. The generators now check first.
- The plugin used two API calls that Unity 2021.3 and 2022.1 do not have. Both are now behind a version check. **We have not been able to test on 2021.3 or 2022.1.**

### Changed: some calls that used to go through now return an error
- `simulate_mouse` with `move` takes a position in the Game view. Pass `relative: true` to move by an offset.
- `open_scene`, `unload_scene` and the build tools refuse while a scene they need is unsaved.
- After a timeout or a lost connection, the error says that the command may already have run. Check before you repeat it.

### Known limits
- The fixes for Animation Rigging, Netcode, XR and ECS follow the packages' documentation. They have not been run with those packages installed.
- Simulated keyboard and mouse input was not run in a live editor for this version. On macOS it was only compiled.
- Undo covers scene edits, not files. Files written by a tool stay after an undo.
- A generated script may not compile when its file name equals a field or method inside, such as `TakeDamage.cs`.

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
