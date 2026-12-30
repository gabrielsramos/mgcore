using System.Reflection;
using System.Text.Json;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using mgcore.Rendering;

namespace mgcore.Serialization;

/// <summary>Entities restored from a <see cref="SceneData"/>, ready to register in a scene.</summary>
public sealed record LoadedScene(string Name, IReadOnlyList<RenderEntity> World, IReadOnlyList<RenderEntity> UI)
{
    public void AddTo(RenderScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        foreach (var root in World) scene.AddWorld(root);
        foreach (var root in UI) scene.AddUI(root);
    }
}

/// <summary>
/// Converts between runtime entities and saved data. Problems that should not stop a load
/// (missing texture, unknown component, duplicate ID) are reported as warnings; saving
/// fails on components that cannot be serialized, so data is never dropped silently.
/// </summary>
public sealed class EntitySerializer
{
    public const int SceneVersion = 1;

    private readonly Func<string, Texture2D> _loadTexture;
    private readonly Action<string> _warn;
    private readonly IReadOnlyDictionary<string, Type> _componentTypes;

    /// <param name="componentAssemblies">
    /// Assemblies scanned for [EntityComponent] types. Defaults to the entry (game) assembly and mgcore.
    /// </param>
    /// <param name="warn">Receives warnings. Defaults to standard error.</param>
    public EntitySerializer(ContentManager content, IEnumerable<Assembly>? componentAssemblies = null,
        Action<string>? warn = null)
        : this(LoadFrom(content), componentAssemblies, warn) { }

    public EntitySerializer(Func<string, Texture2D> loadTexture, IEnumerable<Assembly>? componentAssemblies = null,
        Action<string>? warn = null)
    {
        _loadTexture = loadTexture ?? throw new ArgumentNullException(nameof(loadTexture));
        _warn = warn ?? (message => Console.Error.WriteLine($"[mgcore serialization] {message}"));
        _componentTypes = EntityComponentKeys.Discover(componentAssemblies ?? DefaultAssemblies());
    }

    /// <summary>Registered component keys and their types.</summary>
    public IReadOnlyDictionary<string, Type> ComponentTypes => _componentTypes;

    public EntityData ToData(RenderEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var components = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, component) in entity.Components
                     .Select(c => (Key: EntityComponentKeys.Of(c.GetType()), Component: c))
                     .OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            var type = component.GetType();
            if (!_componentTypes.TryGetValue(key, out var registered) || registered != type)
                _warn($"{Describe(entity)}: component {type.FullName} (\"{key}\") is not in the scanned assemblies; it will not load back.");
            try { components[key] = JsonSerializer.SerializeToElement(component, type, MgJson.Options); }
            catch (Exception error) when (error is NotSupportedException or JsonException or InvalidOperationException)
            {
                throw new InvalidOperationException(
                    $"{Describe(entity)}: component \"{key}\" ({type.FullName}) cannot be serialized: {error.Message}", error);
            }
        }

        string? texture = null;
        if (entity.Texture is { } t)
        {
            if (string.IsNullOrEmpty(t.Name))
                _warn($"{Describe(entity)}: texture has no content name (created in code?); saved without a texture.");
            else texture = t.Name;
        }

        return new EntityData
        {
            Id = entity.Id,
            Name = entity.DebugName,
            Texture = texture,
            Position = entity.Position,
            Scale = entity.Scale,
            Origin = entity.Origin,
            SourceRectangle = entity.SourceRectangle,
            ClipRectangle = entity.ClipRectangle,
            Color = entity.Color,
            Effects = entity.Effects,
            LayerDepth = entity.LayerDepth,
            Tags = new Dictionary<string, string>(entity.Tags),
            Components = components,
            Children = entity.Children.Where(IsSaved).Select(ToData).ToList()
        };
    }

    public SceneData ToData(string name, RenderScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return new SceneData
        {
            Version = SceneVersion,
            Name = name,
            World = scene.WorldRoots.Where(IsSaved).Select(ToData).ToList(),
            UI = scene.UIRoots.Where(IsSaved).Select(ToData).ToList()
        };
    }

    /// <summary>Builds a new entity tree. IDs come from the data unless empty or repeated.</summary>
    public RenderEntity ToRuntime(EntityData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return ToRuntime(data, new HashSet<Guid>());
    }

    public LoadedScene ToRuntime(SceneData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Version is < 1 or > SceneVersion)
            throw new NotSupportedException($"Scene \"{data.Name}\" has format version {data.Version}; this mgcore reads 1 to {SceneVersion}.");
        var ids = new HashSet<Guid>();
        return new LoadedScene(data.Name,
            (data.World ?? []).Select(e => ToRuntime(e, ids)).ToArray(),
            (data.UI ?? []).Select(e => ToRuntime(e, ids)).ToArray());
    }

    public static string Serialize(SceneData data) => JsonSerializer.Serialize(data, MgJson.Options);
    public static string Serialize(EntityData data) => JsonSerializer.Serialize(data, MgJson.Options);

    public static SceneData DeserializeScene(string json) =>
        JsonSerializer.Deserialize<SceneData>(json, MgJson.Options) ?? throw new JsonException("The scene file is empty.");

    public static EntityData DeserializeEntity(string json) =>
        JsonSerializer.Deserialize<EntityData>(json, MgJson.Options) ?? throw new JsonException("The entity file is empty.");

    private RenderEntity ToRuntime(EntityData data, HashSet<Guid> ids)
    {
        var id = data.Id;
        if (id == Guid.Empty || !ids.Add(id))
        {
            if (id != Guid.Empty) _warn($"Entity \"{data.Name}\" repeats ID {id}; a new ID was assigned.");
            id = Guid.NewGuid();
            ids.Add(id);
        }

        var entity = new RenderEntity
        {
            Id = id,
            DebugName = data.Name,
            Position = data.Position,
            Scale = data.Scale,
            Origin = data.Origin,
            SourceRectangle = data.SourceRectangle,
            ClipRectangle = data.ClipRectangle,
            Color = data.Color,
            Effects = data.Effects,
            LayerDepth = data.LayerDepth
        };

        if (!string.IsNullOrEmpty(data.Texture))
        {
            try { entity.Texture = _loadTexture(data.Texture); }
            catch (Exception error)
            {
                _warn($"{Describe(entity)}: texture \"{data.Texture}\" could not be loaded ({error.Message}); loaded without a texture.");
            }
        }

        if (data.Tags is not null)
            foreach (var (key, value) in data.Tags) entity.Tags[key] = value;

        foreach (var (key, json) in data.Components ?? new Dictionary<string, JsonElement>())
        {
            if (!_componentTypes.TryGetValue(key, out var type))
            {
                _warn($"{Describe(entity)}: unknown component \"{key}\" was skipped; saving again will drop it.");
                continue;
            }
            try
            {
                var component = json.Deserialize(type, MgJson.Options)
                    ?? throw new JsonException("The component value is null.");
                entity.SetComponent(type, component);
            }
            catch (Exception error) when (error is JsonException or NotSupportedException or ArgumentException)
            {
                _warn($"{Describe(entity)}: component \"{key}\" could not be read ({error.Message}); it was skipped and saving again will drop it.");
            }
        }

        foreach (var child in data.Children ?? []) entity.AddChild(ToRuntime(child, ids));
        return entity;
    }

    private static bool IsSaved(RenderEntity entity) => !entity.EditorOnly;

    private static string Describe(RenderEntity entity) =>
        $"Entity \"{entity.DebugName ?? entity.Id.ToString()}\"";

    private static Func<string, Texture2D> LoadFrom(ContentManager content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return name => content.Load<Texture2D>(name);
    }

    private static IEnumerable<Assembly> DefaultAssemblies()
    {
        if (Assembly.GetEntryAssembly() is { } entry) yield return entry;
        yield return typeof(EntitySerializer).Assembly;
    }
}
