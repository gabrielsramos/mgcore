# Scene inspection

The Debug-only side of the connection to mg-interface: the named-pipe bridge, debug windows,
the shared selection, and editing in the viewport. For how to use them from a game, see the
[mgcore README](../README.md); for the protocol, see
[SCENE_INSPECTION.md](../../mg-interface/SCENE_INSPECTION.md).

| File | Role |
|---|---|
| `DebugRuntime` | One session: owns the bridge and runs the interface's commands on Update |
| `SceneInspectionBridge` | Named-pipe server; sends snapshots, windows and selections (protocol version 2) |
| `DebugWindowCatalog` | Finds debug windows, builds them and applies their clicks and values |
| `EditorSelection` | The selected entity, shared by the game and the interface |
| `EntityHighlight` | Bounds for the red outline and for clicks |
| `ViewportEditor` | Edit mode: select, drag, delete, pan, zoom and the grid |
| `SceneEditorWindow` | The Scene editor window; its logic is in `Scenes/SceneEditor` |

The window builder and context that games use are in `Debugging`.

## How it runs

`GameHost.Run` starts the session when `MG_INTERFACE_INSPECTION_PIPE` is set, which mg-interface
does on Play. Without that variable, no transport starts. All scenes share the session's bridge,
and `Renderer.DrawScene` publishes the scene it draws, at most every 100 ms. Transport runs in the
background and keeps only the latest pending snapshot, so a slow interface cannot stall the game.

Games that call `game.Run` directly get a bridge owned by their `RenderScene` instead, without
debug windows. They must dispose one inspected scene before drawing another.

Commands from the interface arrive on a background thread and are queued for Update. Selection is
cleared on disconnect.

## Editor compilation convention

Entirely editor-only C# files use the `.editor.cs` suffix. The project excludes
`**/*.editor.cs` unless Configuration=Debug. Folder names do not control compilation.

Files shared with production, such as `GameHost.cs`, `Renderer.cs`, `RenderScene.cs` and
`SceneManager.cs`, keep their normal names and wrap only editor-specific sections in
`#if DEBUG` / `#endif`.
