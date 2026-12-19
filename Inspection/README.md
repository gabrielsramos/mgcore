# Scene inspection

RenderScene owns explicit world/UI root collections and its optional inspection
bridge. Renderer.DrawScene renders the roots with the scene's WorldTransform and
publishes inspection automatically after rendering. Existing renderer APIs work.

The first DrawScene call enables a current-user named-pipe server when
MG_INTERFACE_INSPECTION_PIPE is configured. Outside the interface, no transport
starts. Default publishing interval is 100 ms; background transport keeps only
the latest pending snapshot. Dispose RenderScene during game shutdown, and before
switching to another inspected scene. The bridge is internal to mgcore: games
only register roots, call DrawScene, and dispose the scene.

See ../mg-interface/SCENE_INSPECTION.md for the integration example, version 1
protocol. ChuzzleClone is intentionally unchanged.

Debug builds include inspection sources and scene/renderer hooks; Release builds exclude them. Rider uses the standard solution configuration to include and analyze editor sources. Enabled builds also require the pipe environment variable to start transport.


The pipe is duplex: selectEntity commands set or clear the selected ID. DrawScene draws a red outline using sprite bounds and the appropriate world/UI transform. Selection is cleared on disconnect. All selection and outline code (including the pixel texture) is compiled out when inspection is disabled.



## Editor compilation convention

Entirely editor-only C# files use the `.editor.cs` suffix. The project excludes
`**/*.editor.cs` unless Configuration=Debug.
Folder names do not control compilation. This includes the context, window API,
catalog, runtime, pipe bridge, and entity highlighting implementation.

Files shared with production, such as GameHost.cs, Renderer.cs, and RenderScene.cs,
keep their normal names and wrap only editor-specific sections in
`#if DEBUG` / `#endif`.


