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

    private readonly IReadOnlyDictionary<string, Type> _types;
    private readonly Dictionary<Type, Scene> _instances = new();
    private Type? _pending;
    private Renderer? _renderer;
    private EntitySerializer? _serializer;
#if DEBUG
    internal ViewportEditor Editor { get; } = new();
#endif

    /// <param name="sceneAssembly">Where to look for scenes. Defaults to the game's assembly.</param>
    public SceneManager(Game game, Assembly? sceneAssembly = null) : base(game)
    {
        _types = Discover(sceneAssembly ?? game.GetType().Assembly);
    }

    /// <summary>Scene files folder, relative to the project (Debug) or the executable.</summary>
    public string ScenesFolder { get; init; } = Path.Combine("Content", "Scenes");

    /// <summary>Scene names that can be passed to <see cref="Switch(string)"/>.</summary>
    public IReadOnlyCollection<string> SceneNames => _types.Keys.ToArray();

    public Scene? Active { get; private set; }

    /// <summary>Raised after a switch, with the previous scene (or null) and the new one.</summary>
    public event Action<Scene?, Scene>? ActiveChanged;

    /// <summary>Used to load scene files. Scans the game's assembly and mgcore for components.</summary>
    public EntitySerializer Serializer => _serializer ??= new EntitySerializer(Game.Content,
        [Game.GetType().Assembly, typeof(SceneManager).Assembly]);

    public void Switch<T>() where T : Scene => Request(typeof(T));

    public void Switch(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!_types.TryGetValue(name, out var type))
            throw new ArgumentException($"No scene named \"{name}\". Known scenes: {string.Join(", ", _types.Keys)}.", nameof(name));
        Request(type);
    }

    /// <summary>Returns the scene, creating and loading it if needed. Content must already be available.</summary>
    public T Get<T>() where T : Scene => (T)GetOrCreate(typeof(T));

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
        if (Active is not null && _renderer is not null) Active.Draw(gameTime, _renderer);
#if DEBUG
        Editor.Draw(GraphicsDevice);
#endif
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
        if (!_types.Values.Contains(type))
            throw new ArgumentException(
                $"{type.FullName} is not a scene this manager found (public, concrete, parameterless constructor, in the scanned assembly).",
                nameof(type));
        _pending = type;
    }

    private void ApplyPending()
    {
        if (_pending is not { } type) return;
        _pending = null;
        var next = GetOrCreate(type);
        if (ReferenceEquals(next, Active)) return;
        var previous = Active;
        previous?.Exit();
        Active = next;
        next.Enter();
        Console.WriteLine($"[Scenes] Active scene: {next.Name}");
        ActiveChanged?.Invoke(previous, next);
    }

    private Scene GetOrCreate(Type type)
    {
        if (_instances.TryGetValue(type, out var existing)) return existing;
        var name = _types.First(pair => pair.Value == type).Key;
        var scene = (Scene)Activator.CreateInstance(type)!;
        _instances.Add(type, scene);
        try { scene.Initialize(this, name, LoadData(type, name)); }
        catch
        {
            _instances.Remove(type);
            scene.Dispose();
            throw;
        }
        return scene;
    }

    private LoadedScene? LoadData(Type type, string name)
    {
        if (type.GetCustomAttribute<SceneDataAttribute>() is null) return null;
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
