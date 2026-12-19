using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace mgcore.Serialization;

/// <summary>
/// Saved form of a <see cref="Rendering.RenderEntity"/> and its subtree. Omitted fields keep
/// the runtime defaults (scale one, white, no texture), so short hand-written files load.
/// </summary>
public sealed record EntityData
{
    /// <summary>Empty means "generate one on load".</summary>
    public Guid Id { get; init; }
    public string? Name { get; init; }
    /// <summary>Content asset name, as passed to ContentManager.Load (for example "balls/green").</summary>
    public string? Texture { get; init; }
    public Vector2 Position { get; init; }
    public Vector2 Scale { get; init; } = Vector2.One;
    public Vector2? Origin { get; init; }
    public Rectangle? SourceRectangle { get; init; }
    public Rectangle? ClipRectangle { get; init; }
    public Color Color { get; init; } = Color.White;
    public SpriteEffects Effects { get; init; }
    public float LayerDepth { get; init; }
    public Dictionary<string, string> Tags { get; init; } = new();
    /// <summary>Component key to its JSON value; see <see cref="Rendering.EntityComponentAttribute"/>.</summary>
    public Dictionary<string, JsonElement> Components { get; init; } = new();
    public List<EntityData> Children { get; init; } = new();
}

/// <summary>Saved form of a scene's world and UI roots.</summary>
public sealed record SceneData
{
    public int Version { get; init; } = EntitySerializer.SceneVersion;
    public string Name { get; init; } = "";
    public List<EntityData> World { get; init; } = new();
    public List<EntityData> UI { get; init; } = new();
}
