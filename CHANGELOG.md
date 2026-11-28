# Changelog

Unity MCP Pro editor plugin. The MCP server is distributed separately (itch.io).

## [1.5.0] - 2026-11-28
### Fixed
- `create_canvas`: the EventSystem input module now follows Active Input Handling. It uses `InputSystemUIInputModule` when the new Input System is active, and swaps out `StandaloneInputModule` when the legacy Input Manager is disabled.
- `bake_navmesh` (Unity 6): adds a `NavMeshSurface` if the scene has none, and saves the baked NavMesh data as an asset next to the scene.
- Compiles on every Unity 2021.3+ patch: `FindObjectsByType` helpers fall back to `FindObjectsOfType` below 2022.3, and Unity 6000.5+ uses the sort-mode-free overloads.
- Server Setup window: detects the `server/` folder next to the plugin, adds a **Browse...** button, no longer deadlocks during `npm install`, uses `--omit=dev`, and uses a login shell on macOS/Linux.

## [1.4.0] - 2026-07-01
- Unity 6000.5 support (EntityId APIs, Roslyn discovery, response-file compiler arguments).
- Project handshake for multi-editor routing.
- No warnings on 6000.5.
