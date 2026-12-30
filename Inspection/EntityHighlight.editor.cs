using Microsoft.Xna.Framework;
using mgcore.Rendering;

namespace mgcore.Inspection;

internal readonly record struct HighlightBounds(float X, float Y, float Width, float Height);
internal static class EntityHighlight
{
    internal static HighlightBounds SpriteBounds(Vector2 worldPosition, Rectangle source, Vector2? origin, Vector2 scale)
    {
        // Matches SpriteBatch: the origin is scaled with the sprite, and negative scale flips around it.
        var pivot = origin ?? new Vector2(source.Width / 2f, source.Height / 2f);
        var left = worldPosition.X - pivot.X * scale.X;
        var top = worldPosition.Y - pivot.Y * scale.Y;
        var right = left + source.Width * scale.X;
        var bottom = top + source.Height * scale.Y;
        return new(Math.Min(left, right), Math.Min(top, bottom), Math.Abs(right - left), Math.Abs(bottom - top));
    }

    internal static HighlightBounds Bounds(RenderEntity selected)
    {
        HighlightBounds? bounds = null;
        void Visit(RenderEntity entity)
        {
            if (entity.Texture is { } texture)
            {
                var sprite = SpriteBounds(entity.WorldPosition,
                    entity.SourceRectangle ?? new Rectangle(0, 0, texture.Width, texture.Height), entity.Origin, entity.Scale);
                if (bounds is { } previous)
                {
                    var x = Math.Min(previous.X, sprite.X);
                    var y = Math.Min(previous.Y, sprite.Y);
                    bounds = new(x, y, Math.Max(previous.X + previous.Width, sprite.X + sprite.Width) - x,
                        Math.Max(previous.Y + previous.Height, sprite.Y + sprite.Height) - y);
                }
                else bounds = sprite;
            }
            // Editing aids are not part of an entity's size, unless they are what is selected.
            foreach (var child in entity.Children)
                if (!child.EditorOnly || selected.EditorOnly) Visit(child);
        }
        // A sprite gets its own box; a textureless container gets its descendants' bounds.
        if (selected.Texture is { } texture)
            return SpriteBounds(selected.WorldPosition,
                selected.SourceRectangle ?? new Rectangle(0, 0, texture.Width, texture.Height), selected.Origin, selected.Scale);
        Visit(selected);
        return bounds ?? new HighlightBounds(selected.WorldPosition.X - 6, selected.WorldPosition.Y - 6, 12, 12);
    }
}
