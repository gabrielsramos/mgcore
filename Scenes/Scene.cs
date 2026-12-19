using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using mgcore.Rendering;
using mgcore.Serialization;

namespace mgcore.Scenes;

/// <summary>
/// Loads the scene's entities from a saved scene file before <see cref="Scene.Load"/> runs.
/// The file is "&lt;name&gt;.scene" in <see cref="SceneManager.ScenesFolder"/>, and the name
/// also becomes the scene's name.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SceneDataAttribute(string name) : Attribute
{
    public string Name { get; } = string.IsNullOrWhiteSpace(name)
        ? throw new ArgumentException("A scene name is required.", nameof(name)) : name;
}

/// <summary>
/// A game scene with its own entities and camera. Public concrete subclasses with a public
/// parameterless constructor are found by <see cref="SceneManager"/>. A scene is created and
/// loaded the first time it is used, keeps its state while inactive, and is disposed with
/// the manager.
/// </summary>
public abstract class Scene : IDisposable
{
    private SceneManager? _manager;
    private bool _disposed;

    /// <summary>The <see cref="SceneDataAttribute"/> name, or the class name.</summary>
    public string Name { get; private set; } = "";

    public SceneManager Manager =>
        _manager ?? throw new InvalidOperationException("This scene has not been loaded by a SceneManager yet.");

    public Game Game => Manager.Game;
    public ContentManager Content => Game.Content;
    public GraphicsDevice GraphicsDevice => Game.GraphicsDevice;

    /// <summary>The entities this scene draws and publishes for inspection.</summary>
    public RenderScene Render { get; } = new();

    /// <summary>Drives the world pass. Starts at the identity view (centered, zoom 1).</summary>
    public Camera Camera { get; private set; } = null!;

    public bool IsActive => _manager?.Active == this;

    internal void Initialize(SceneManager manager, string name, LoadedScene? data)
    {
        _manager = manager;
        Name = name;
        Camera = new Camera(GraphicsDevice.Viewport);
        Render.Camera = Camera;
        data?.AddTo(Render);
        Load();
    }

    /// <summary>Runs once, the first time the scene is used. Saved entities are already in <see cref="Render"/>.</summary>
    protected virtual void Load() { }

    /// <summary>Runs each time the scene becomes active.</summary>
    protected internal virtual void Enter() { }

    /// <summary>Runs each time another scene replaces this one.</summary>
    protected internal virtual void Exit() { }

    protected internal virtual void Update(GameTime gameTime) { }

    /// <summary>Draws <see cref="Render"/>. Override to draw extra things before or after it.</summary>
    protected internal virtual void Draw(GameTime gameTime, Renderer renderer) => renderer.DrawScene(Render);

    /// <summary>First entity named <paramref name="debugName"/> in the world, then UI, roots (depth first).</summary>
    public RenderEntity? Find(string debugName)
    {
        ArgumentNullException.ThrowIfNull(debugName);
        static RenderEntity? Search(IEnumerable<RenderEntity> entities, string name)
        {
            foreach (var entity in entities)
            {
                if (entity.DebugName == name) return entity;
                if (Search(entity.Children, name) is { } child) return child;
            }
            return null;
        }
        return Search(Render.WorldRoots, debugName) ?? Search(Render.UIRoots, debugName);
    }

    /// <summary>Like <see cref="Find"/>, but throws when the entity is missing.</summary>
    public RenderEntity Require(string debugName) =>
        Find(debugName) ?? throw new InvalidOperationException($"Scene \"{Name}\" has no entity named \"{debugName}\".");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Release game-owned resources here; call the base to dispose <see cref="Render"/>.</summary>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing) Render.Dispose();
    }
}
