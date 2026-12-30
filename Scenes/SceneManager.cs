using System.Reflection;
using Microsoft.Xna.Framework;
using mgcore.IO;
using mgcore.Rendering;
using mgcore.Serialization;
#if DEBUG
using mgcore.Inspection;
#endif

namespace mgcore.Scenes;

/// <summary>
/// Finds the game's scenes, switches between them, and updates and draws the active one.
/// Add it to <c>Game.Components</c> and choose the starting scene with <see cref="Switch{T}"/>
/// in <c>Initialize</c>. A switch takes effect at the start of the next update, so the
/// current frame always finishes in one scene.
/// </summary>
public sealed class SceneManager : DrawableGameComponent
{
    public const string SceneFileExtension = ".scene";
    public const string EntityFileExtension = ".entity";

    private readonly IReadOnlyDictionary<string, Type> _types;
    private readonly Dictionary<string, Scene> _instances = new(StringComparer.Ordinal);
    private string? _pending;
    private Renderer? _renderer;
    private EntitySerializer? _serializer;
#if DEBUG
    internal ViewportEditor Editor { get; } = new();

    /// <summary>
    /// Whether the active scene is being edited instead of run. While it is, the game may add
    /// <see cref="RenderEntity.EditorOnly"/> entities to it. Debug builds only.
    /// </summary>
    public bool IsEditing => Editor.IsEditing;

    internal SceneEditor SceneEditor => _sceneEditor ??= new SceneEditor(this);
    private SceneEditor? _sceneEditor;

    /// <summary>The editor's canvas. It is not one of the game's scenes, so it has no entry in SceneNames.</summary>
    internal EditorScene EditorScene => (EditorScene)GetOrCreate(EditorScene.Key);
    internal void SwitchToEditor() => _pending = EditorScene.Key;

    /// <summary>Where the project keeps its scene files, or null outside a source checkout.</summary>
    internal string? SceneFilesFolder => InProject(ScenesFolder);

    /// <summary>Where the project keeps its entity templates, or null outside a source checkout.</summary>
    internal string? EntityFilesFolder => InProject(EntitiesFolder);

    /// <summary>Names of the scene files in the project, whether or not they have a class.</summary>
    internal string[] SceneFiles => NamesIn(SceneFilesFolder, SceneFileExtension);

    internal string[] EntityFiles => NamesIn(EntityFilesFolder, EntityFileExtension);

    private static string? InProject(string folder) =>
        ProjectPaths.ProjectDirectory is { } project ? Path.Combine(project, folder) : null;

    private static string[] NamesIn(string? folder, string extension) => folder is not null && Directory.Exists(folder)
        ? Directory.EnumerateFiles(folder, "*" + extension)
            .Select(file => Path.GetFileNameWithoutExtension(file)!)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray()
        : [];

    internal bool HasSceneClass(string name) => _types.Keys.Contains(name, StringComparer.OrdinalIgnoreCase);
#endif

    /// <param name="sceneAssembly">Where to look for scenes. Defaults to the game's assembly.</param>
    public SceneManager(Game game, Assembly? sceneAssembly = null) : base(game)
    {
        _types = Discover(sceneAssembly ?? game.GetType().Assembly);
    }

    /// <summary>Scene files folder, relative to the project (Debug) or the executable.</summary>
    public string ScenesFolder { get; init; } = Path.Combine("Content", "Scenes");

    /// <summary>
    /// Where the scene editor (Debug builds) keeps entity templates, relative to the project.
    /// Scenes store copies, so the game does not need these files.
    /// </summary>
    public string EntitiesFolder { get; init; } = Path.Combine("Content", "Entities");

    /// <summary>
    /// Where the scene editor (Debug builds) creates scripts for new scenes, relative to the
    /// project. Their namespace is the game class's namespace followed by these folders.
    /// </summary>
    public string ScriptsFolder { get; init; } = Path.Combine("Scripts", "Scenes");

    /// <summary>
    /// Scene names that can be passed to <see cref="Switch(string)"/>. Debug builds include
    /// scene files that have no compiled class yet; those show their entities and run no code.
    /// </summary>
    public IReadOnlyCollection<string> SceneNames =>
#if DEBUG
        _types.Keys.Concat(SceneFiles.Where(name => !HasSceneClass(name))).ToArray();
#else
        _types.Keys.ToArray();
#endif

    /// <summary>Raised when the scene editor (Debug builds) adds a scene to <see cref="SceneNames"/>.</summary>
    public event Action? SceneNamesChanged;

    public Scene? Active { get; private set; }

    /// <summary>Raised after a switch, with the previous scene (or null) and the new one.</summary>
    public event Action<Scene?, Scene>? ActiveChanged;

    /// <summary>Used to load scene files. Scans the game's assembly and mgcore for components.</summary>
    public EntitySerializer Serializer => _serializer ??= CreateSerializer();

    internal EntitySerializer CreateSerializer(Action<string>? warn = null) => new(Game.Content,
        [Game.GetType().Assembly, typeof(SceneManager).Assembly], warn);

    public void Switch<T>() where T : Scene => Request(typeof(T));

    public void Switch(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!SceneNames.Contains(name))
            throw new ArgumentException($"No scene named \"{name}\". Known scenes: {string.Join(", ", SceneNames)}.", nameof(name));
        _pending = name;
    }

    /// <summary>Returns the scene, creating and loading it if needed. Content must already be available.</summary>
    public T Get<T>() where T : Scene => (T)GetOrCreate(_types.First(pair => pair.Value == typeof(T)).Key);

    /// <summary>
    /// The file a scene's data loads from: the project's copy in Debug builds when one exists
    /// (so edits apply without a rebuild), otherwise the copy beside the executable.
    /// </summary>
    public string? FindSceneFile(string name)
    {
        var file = Path.Combine(ScenesFolder, name + SceneFileExtension);
#if DEBUG
        if (ProjectPaths.ProjectDirectory is { } project && File.Exists(Path.Combine(project, file)))
            return Path.Combine(project, file);
#endif
        var output = Path.Combine(AppContext.BaseDirectory, file);
        return File.Exists(output) ? output : null;
    }

    protected override void LoadContent()
    {
        _renderer = new Renderer(GraphicsDevice);
        base.LoadContent();
    }

    public override void Update(GameTime gameTime)
    {
        ApplyPending();
#if DEBUG
        // Edit mode pauses the scene, so its input and gameplay cannot fight the edits.
        if (!Editor.Update(Active))
#endif
            Active?.Update(gameTime);
        base.Update(gameTime);
    }

    public override void Draw(GameTime gameTime)
    {
        // A switch requested before the first update still shows on the first frame.
        if (Active is null) ApplyPending();
#if DEBUG
        Editor.DrawGrid(GraphicsDevice);
#endif
        if (Active is not null && _renderer is not null) Active.Draw(gameTime, _renderer);
        base.Draw(gameTime);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var scene in _instances.Values) scene.Dispose();
            _instances.Clear();
            Active = null;
#if DEBUG
            Editor.Dispose();
#endif
        }
        base.Dispose(disposing);
    }

    private void Request(Type type)
    {
        if (_types.FirstOrDefault(pair => pair.Value == type).Key is not { } name)
            throw new ArgumentException(
                $"{type.FullName} is not a scene this manager found (public, concrete, parameterless constructor, in the scanned assembly).",
                nameof(type));
        _pending = name;
    }

    private void ApplyPending()
    {
        if (_pending is not { } name) return;
        _pending = null;
        Scene next;
#if DEBUG
        try { next = GetOrCreate(name); }
        catch (Exception error) when (Active is not null && !_types.ContainsKey(name))
        {
            // Any file in the folder is offered, so a bad one must not end the game.
            Console.Error.WriteLine($"[Scenes] Could not open \"{name}\": {error.Message}");
            return;
        }
#else
        next = GetOrCreate(name);
#endif
        if (ReferenceEquals(next, Active)) return;
        var previous = Active;
        previous?.Exit();
        Active = next;
        next.Enter();
        Console.WriteLine($"[Scenes] Active scene: {next.Name}");
        ActiveChanged?.Invoke(previous, next);
    }

    /// <summary>
    /// Makes a saved scene available and drops its loaded copy, so it opens with the new contents.
    /// Scenes that do not use their file, and the active scene, are left alone.
    /// </summary>
    internal void SceneFileSaved(string name, bool isNew)
    {
        if (_instances.TryGetValue(name, out var loaded) && loaded != Active && UsesSceneFile(loaded.GetType()))
        {
            _instances.Remove(name);
            loaded.Dispose();
        }
        if (isNew) SceneNamesChanged?.Invoke();
    }

    private static bool UsesSceneFile(Type type) =>
#if DEBUG
        type == typeof(FileScene) ||
#endif
        type.GetCustomAttribute<SceneDataAttribute>() is not null;

    private Type TypeOf(string name) =>
#if DEBUG
        name == EditorScene.Key ? typeof(EditorScene) : _types.GetValueOrDefault(name, typeof(FileScene));
#else
        _types[name];
#endif

    private Scene GetOrCreate(string name)
    {
        if (_instances.TryGetValue(name, out var existing)) return existing;
        var type = TypeOf(name);
        var scene = (Scene)Activator.CreateInstance(type)!;
        _instances.Add(name, scene);
        try { scene.Initialize(this, name, LoadData(type, name)); }
        catch
        {
            _instances.Remove(name);
            scene.Dispose();
            throw;
        }
        return scene;
    }

    private LoadedScene? LoadData(Type type, string name)
    {
        if (!UsesSceneFile(type)) return null;
        var path = FindSceneFile(name);
        if (path is null)
        {
#if DEBUG
            Console.WriteLine($"[Scenes] No data file for \"{name}\" in {ScenesFolder}; starting it empty.");
            return null;
#else
            throw new FileNotFoundException($"Scene \"{name}\" has no data file in {ScenesFolder}.");
#endif
        }
        return Serializer.ToRuntime(EntitySerializer.DeserializeScene(File.ReadAllText(path)));
    }

    private static IReadOnlyDictionary<string, Type> Discover(Assembly assembly)
    {
        IEnumerable<Type> types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error) { types = error.Types.OfType<Type>(); }

        var scenes = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var type in types.Where(t => typeof(Scene).IsAssignableFrom(t) && !t.IsAbstract)
                     .OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            if (!type.IsVisible || type.ContainsGenericParameters || type.GetConstructor(Type.EmptyTypes) is null)
                throw new InvalidOperationException(
                    $"Scene {type.FullName} must be public, non-generic and have a public parameterless constructor.");
            var name = type.GetCustomAttribute<SceneDataAttribute>()?.Name ?? type.Name;
            if (scenes.TryGetValue(name, out var existing))
                throw new InvalidOperationException($"Scene name \"{name}\" is used by both {existing.FullName} and {type.FullName}.");
            scenes.Add(name, type);
        }
        return scenes;
    }
}
