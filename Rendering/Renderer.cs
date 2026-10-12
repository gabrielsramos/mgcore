using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
#if MG_INTERFACE_INSPECTION
using mgcore.Inspection;
#endif

namespace mgcore.Rendering;

/// <summary>
/// Draws entity trees with a SpriteBatch. Supports world-space rendering under
/// a camera transform and screen-space UI rendering without one.
/// </summary>
public class Renderer
{
    private readonly SpriteBatch _spriteBatch;

#if MG_INTERFACE_INSPECTION
    private readonly Texture2D _pixelTexture;
#endif

    public Renderer(GraphicsDevice graphicsDevice)
    {
        _spriteBatch = new SpriteBatch(graphicsDevice);
        
#if MG_INTERFACE_INSPECTION
        _pixelTexture = new Texture2D(graphicsDevice, 1, 1);
        _pixelTexture.SetData(new[] { Color.White });
#endif
    }

    public void DrawScene(RenderScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        scene.ValidateRoots();
        DrawWorld(scene.WorldRoots, scene.WorldTransform);
        DrawUI(scene.UIRoots);
#if MG_INTERFACE_INSPECTION
        scene.PublishInspection();
        if (scene.GetInspectionSelection() is { } selection)
            DrawInspectionHighlight(EntityHighlight.Bounds(selection.Entity), selection.IsUI ? Matrix.Identity : scene.WorldTransform);
#endif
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
    
#if MG_INTERFACE_INSPECTION
    private void DrawInspectionHighlight(HighlightBounds bounds, Matrix transform)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
            null, null, null, transform);
        void Line(float x, float y, float width, float height) =>
            _spriteBatch.Draw(_pixelTexture, new Vector2(x, y), null, Color.Red, 0,
                Vector2.Zero, new Vector2(width, height), SpriteEffects.None, 0);
        var thickness = Math.Min(2f, Math.Min(bounds.Width, bounds.Height));
        Line(bounds.X, bounds.Y, bounds.Width, thickness);
        Line(bounds.X, bounds.Y + bounds.Height - thickness, bounds.Width, thickness);
        Line(bounds.X, bounds.Y, thickness, bounds.Height);
        Line(bounds.X + bounds.Width - thickness, bounds.Y, thickness, bounds.Height);
        _spriteBatch.End();
    }
#endif
}
