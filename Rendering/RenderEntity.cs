using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace mgcore.Rendering;

/// <summary>
/// A node in an entity tree. Holds a local position, optional sprite data,
/// arbitrary string data, and children positioned relative to it.
/// A null <see cref="Texture"/> makes this a container/pivot node — it is
/// skipped visually but its children are still drawn.
/// </summary>
public class RenderEntity
{
    private readonly List<RenderEntity> _children = new();
    public Guid Id { get; } = Guid.NewGuid();
    public string? DebugName { get; set; }

    public RenderEntity? Parent { get; private set; }
    public IReadOnlyList<RenderEntity> Children => _children.AsReadOnly();

    public Vector2 Position { get; set; }

    /// <summary>Absolute position, composed by summing positions up the tree.</summary>
    public Vector2 WorldPosition =>
        Parent is null ? Position : Parent.WorldPosition + Position;

    /// <summary>
    /// Optional bounds relative to WorldPosition that clip all descendants, but not
    /// this entity's own sprite. Null disables clipping; nonpositive dimensions hide
    /// descendants. Nested clips intersect. Independent of the sprite's Origin.
    /// </summary>
    public Rectangle? ClipRectangle { get; set; }

    public Texture2D? Texture { get; set; }
    public Rectangle? SourceRectangle { get; set; }
    public Color Color { get; set; } = Color.White;

    /// <summary>Pivot point within the sprite in its own pixels. Null means the center.</summary>
    public Vector2? Origin { get; set; }

    /// <summary>
    /// Sprite scale. One (the default) draws the texture or source rectangle at its own size.
    /// Applies only to this entity's sprite: children keep their own scale and inherit only
    /// position. Negative components flip the sprite around its origin.
    /// </summary>
    public Vector2 Scale { get; set; } = Vector2.One;

    public SpriteEffects Effects { get; set; } = SpriteEffects.None;
    public float LayerDepth { get; set; }

    public Dictionary<string, string> Tags { get; } = new();

    public void AddChild(RenderEntity child)
    {
        ArgumentNullException.ThrowIfNull(child);
        for (var ancestor = this; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor == child)
                throw new ArgumentException("Cannot create an entity cycle.", nameof(child));
        if (child == this)
            throw new ArgumentException("Cannot add an entity as its own child.", nameof(child));
        if (child.Parent == this)
            return;
        child.Parent?.RemoveChild(child);
        child.Parent = this;
        _children.Add(child);
    }

    public void RemoveChild(RenderEntity child)
    {
        if (_children.Remove(child))
            child.Parent = null;
    }

    public void ClearChildren()
    {
        foreach (var child in _children)
            child.Parent = null;
        _children.Clear();
    }
}


