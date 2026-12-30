# mgcore

A small game-engine library for MonoGame DesktopGL games on .NET 10. It holds the code that
games share: entities, scenes, saving, the camera and the editor. Games keep only their own logic.

Debug builds add editor tools, which [mg-interface](../mg-interface/README.md) shows around the
running game. Release builds contain none of them.

The projects are expected to be siblings in one folder: `mgcore`, `mg-interface` and the games.

```powershell
dotnet build -c Debug
dotnet build -c Release
```

## What is in it

| Folder | Contents |
|---|---|
| `GameHost.cs` | `GameHost.Run(game)`, the entry point for every game |
| `Rendering` | `RenderEntity`, `RenderScene`, `Renderer`, `Camera`, `[EntityComponent]` |
| `Scenes` | `Scene`, `[SceneData]`, `SceneManager` and the scene editor |
| `Serialization` | `EntityData`, `SceneData`, `EntitySerializer`, `MgJson` |
| `IO` | `ProjectPaths`, which finds the game's source folder |
| `Inspection`, `Debugging` | Debug windows, selection, viewport editing and the connection to mg-interface |

## Setting up a game

In the game's `.csproj`:

```xml
<ItemGroup>
    <ProjectReference Include="..\mgcore\mgcore.csproj" />
</ItemGroup>

<!-- Editor-only sources are Debug-only. This rule does not carry over from mgcore. -->
<ItemGroup Condition="'$(Configuration)' != 'Debug'">
    <Compile Remove="**/*.editor.cs" />
</ItemGroup>

<!-- Scene files, so builds without the source can load them. -->
<ItemGroup>
    <None Update="Content\Scenes\**\*.scene" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

Run the game through the host in `Program.cs`:

```csharp
using var game = new MyGame();
GameHost.Run(game);
```

Add a `SceneManager` and choose the first scene:

```csharp
public SceneManager Scenes { get; private set; } = null!;

protected override void Initialize()
{
    Scenes = new SceneManager(this);
    Components.Add(Scenes);
    Scenes.Switch<StartScene>();
    base.Initialize();
}

protected override void Draw(GameTime gameTime)
{
    GraphicsDevice.Clear(Color.Cyan);
    base.Draw(gameTime); // draws the active scene
}
```

mg-interface shows the game at 1280 x 720, so use that as the back buffer size.

## Scenes

A scene is a public class with a public parameterless constructor. `SceneManager` finds it in
the game's assembly, creates it the first time it is used, and keeps its state after a switch.

```csharp
[SceneData("Level1")] // optional: loads Content/Scenes/Level1.scene before Load runs
public sealed class Level1Scene : Scene
{
    private RenderEntity _tree = null!;

    protected override void Load() => _tree = Require("Tree"); // by DebugName

    protected override void Update(GameTime gameTime) => _tree.Position += Vector2.UnitX;
}
```

- `Render.AddWorld(entity)` adds an entity that follows `Camera`; `Render.AddUI(entity)` adds one
  in screen space.
- `Scenes.Switch<T>()` and `Scenes.Switch("name")` take effect at the start of the next update.
- `Enter` and `Exit` run each time a scene becomes active or is replaced.

## Entities

A `RenderEntity` has a position, an optional texture and children. Children inherit only their
parent's position, not its scale. An entity without a texture is a container.

Game data goes on entities as components. Each is replaced as a whole, so use records:

```csharp
[EntityComponent("game.health")] // saved under this key, so keep it stable
public sealed record Health(int Current, int Max);

entity.Set(new Health(3, 3));
if (entity.TryGet<Health>(out var health)) entity.Set(health with { Current = health.Current - 1 });
```

Components are saved with their entity and appear in the inspector.

## Scene editor

Every game with a `SceneManager` gets a **Scene editor** debug window in mg-interface (Debug
builds only). **Open canvas** shows an empty scene to edit, apart from the running game. **Edit
mode** also works on a running scene, which it pauses.

| Input | Action |
|---|---|
| Click | Select; a group is selected as a whole |
| Ctrl + click or drag | One part of a group |
| Drag | Move |
| Shift + drag | Move the current selection from anywhere |
| Delete | Remove the selection and its children (no undo) |
| Middle drag, wheel | Pan, zoom |

Click the viewport first so the game receives the keyboard.

- **Scenes** are saved to `Content/Scenes/*.scene` in the source project. The first save also
  writes a class for the scene to `Scripts/Scenes`. It is generated once and then yours to edit;
  restart the game to compile it.
- **Templates** are saved to `Content/Entities/*.entity`. Adding one to a scene makes a copy, so
  later changes to the template do not reach copies already placed.
- **Textures** come from the `.mgcb` files in the content folder.

The folders are `ScenesFolder`, `EntitiesFolder` and `ScriptsFolder` on `SceneManager`.

### Editor-only entities

A game can show its own editing aids by adding entities marked `EditorOnly`. They draw and can
be selected and dragged like any other entity, but they are never saved, and they are removed
when edit mode ends. Add them only while `Scenes.IsEditing` is true, from an `.editor.cs` file:

```csharp
if (Scenes.IsEditing)
    entity.AddChild(new RenderEntity { DebugName = "Marker", Texture = marker, EditorOnly = true });
```

FrogAndRaccoon's `TileFootprint.editor.cs` is a full example: it shows an entity's ground tiles
and turns dragging them into saved data. mgcore itself knows nothing about tiles.

## Debug windows

A game adds its own windows to mg-interface by implementing `IDebugWindow`:

```csharp
[DebugWindow("Status", Dynamic = true)]
public sealed class StatusWindow : IDebugWindow
{
    public void Build(DebugWindowBuilder ui, DebugContext context) =>
        ui.Label("scene", $"Active scene: {context.GetGame<MyGame>().Scenes.Active?.Name}");
}
```

See [SCENE_INSPECTION.md](../mg-interface/SCENE_INSPECTION.md#debug-windows) for the controls,
refreshing and the protocol.

## Editor-only code

Files that exist only for the editor end in `.editor.cs` and are compiled only in Debug. Files
shared with Release wrap their editor parts in `#if DEBUG`. Build both configurations after a
change, since code that uses editor types compiles in Debug and fails in Release.
