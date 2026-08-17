using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace mgcore.Rendering;

/// <summary>
/// Draws entity trees with a SpriteBatch. Supports world-space rendering under
/// a camera transform and screen-space UI rendering without one.
/// </summary>
public class Renderer
{
    private readonly SpriteBatch _spriteBatch;

    private Texture2D _pixelTexture;

    public Renderer(GraphicsDevice graphicsDevice)
    {
        _spriteBatch = new SpriteBatch(graphicsDevice);
        
        _pixelTexture = new Texture2D(graphicsDevice, 1, 1);
        _pixelTexture.SetData(new[] { Color.White });
    }

    public void DrawWorld(IEnumerable<RenderEntity> entities, Matrix? transformMatrix)
    {
        _spriteBatch.Begin(
            SpriteSortMode.Deferred,
            BlendState.AlphaBlend,
            SamplerState.PointClamp,
            null,
            null,
            null,
            transformMatrix);
        DrawTree(entities);
        _spriteBatch.End();
    }

    public void DrawUI(IEnumerable<RenderEntity> entities)
    {
        _spriteBatch.Begin(
            SpriteSortMode.Deferred,
            BlendState.AlphaBlend,
            SamplerState.PointClamp,
            null,
            null,
            null,
            null);
        DrawTree(entities);
        _spriteBatch.End();
    }

    private void DrawTree(IEnumerable<RenderEntity> entities)
    {
        foreach (var entity in entities)
        {
            DrawEntity(entity);
            DrawTree(entity.Children);
        }
    }

    private void DrawEntity(RenderEntity entity)
    {
        if (entity.Texture is null)
            return;

        var source = entity.SourceRectangle
            ?? new Rectangle(0, 0, entity.Texture.Width, entity.Texture.Height);
        var origin = entity.Origin
            ?? new Vector2(source.Width / 2f, source.Height / 2f);
        
#if FALSE
        DrawBorder(new Rectangle(0, 0, source.Width, source.Height), Color.Red,
            worldPosition: entity.WorldPosition - origin);
#endif
        
        _spriteBatch.Draw(
            entity.Texture,
            entity.WorldPosition,
            source,
            entity.Color,
            0f,
            origin,
            Vector2.One,
            entity.Effects,
            entity.LayerDepth);
    }
    
    private void DrawBorder(Rectangle r, Color c, int thickness = 1, Vector2? worldPosition = null)
    {
        // Screen-space top-left corner of the rectangle.
        var position = worldPosition ?? new Vector2(r.X, r.Y);

        // The 1x1 pixel texture is stretched via the destination-rectangle overload.
        void DrawRect(float offsetX, float offsetY, int width, int height) =>
            _spriteBatch.Draw(
                _pixelTexture,
                new Rectangle(
                    (int)(position.X + offsetX),
                    (int)(position.Y + offsetY),
                    width,
                    height),
                c);

        DrawRect(0, 0, r.Width, thickness);                    // top
        DrawRect(0, r.Height - thickness, r.Width, thickness); // bottom
        DrawRect(0, 0, thickness, r.Height);                   // left
        DrawRect(r.Width - thickness, 0, thickness, r.Height); // right
    }
}
