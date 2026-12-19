using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
#if DEBUG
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
    // Culling is off in both batches: negative Scale reverses a sprite's winding order.
    private readonly RasterizerState _clipRasterizer = new()
    {
        ScissorTestEnable = true,
        CullMode = CullMode.None
    };

#if DEBUG
    private readonly Texture2D _pixelTexture;
#endif

    public Renderer(GraphicsDevice graphicsDevice)
    {
        _spriteBatch = new SpriteBatch(graphicsDevice);
        
#if DEBUG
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
#if DEBUG
        scene.PublishInspection();
        if (scene.GetInspectionSelection() is { } selection)
            DrawInspectionHighlight(EntityHighlight.Bounds(selection.Entity), selection.IsUI ? Matrix.Identity : scene.WorldTransform);
#endif
    }

    public void DrawWorld(IEnumerable<RenderEntity> entities, Matrix? transformMatrix)
        => DrawTree(entities, transformMatrix ?? Matrix.Identity);

    public void DrawUI(IEnumerable<RenderEntity> entities)
        => DrawTree(entities, Matrix.Identity);

    private void DrawTree(IEnumerable<RenderEntity> entities, Matrix transform)
    {
        var device = _spriteBatch.GraphicsDevice;
        var previousScissor = device.ScissorRectangle;
        var previousRasterizer = device.RasterizerState;
        var viewport = device.Viewport.Bounds;
        Rectangle? batchClip = null;
        var batchOpen = false;

        void Flush()
        {
            if (!batchOpen) return;
            batchOpen = false;
            _spriteBatch.End();
        }

        void EnsureBatch(Rectangle? clip)
        {
            if (batchOpen && batchClip == clip) return;
            Flush();
            device.ScissorRectangle = clip ?? viewport;
            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend,
                SamplerState.PointClamp, null, clip.HasValue ? _clipRasterizer : RasterizerState.CullNone,
                null, transform);
            batchClip = clip;
            batchOpen = true;
        }

        Rectangle ScreenClip(RenderEntity entity, Rectangle local, Rectangle parentClip)
        {
            if (local.Width <= 0 || local.Height <= 0) return Rectangle.Empty;
            // Scissor rectangles cannot represent rotation, shear or perspective.
            if (transform.M12 != 0 || transform.M21 != 0 ||
                transform.M14 != 0 || transform.M24 != 0 || transform.M44 != 1)
                throw new NotSupportedException(
                    "Entity clipping supports camera translation and axis-aligned scaling only.");

            var position = entity.WorldPosition;
            var first = Vector2.Transform(position + new Vector2(local.X, local.Y), transform);
            var last = Vector2.Transform(position + new Vector2(
                (float)local.X + local.Width, (float)local.Y + local.Height), transform);
            // Round outward and clamp before converting to integer screen coordinates.
            var left = MathF.Max(parentClip.Left, MathF.Floor(MathF.Min(first.X, last.X) + viewport.X));
            var top = MathF.Max(parentClip.Top, MathF.Floor(MathF.Min(first.Y, last.Y) + viewport.Y));
            var right = MathF.Min(parentClip.Right, MathF.Ceiling(MathF.Max(first.X, last.X) + viewport.X));
            var bottom = MathF.Min(parentClip.Bottom, MathF.Ceiling(MathF.Max(first.Y, last.Y) + viewport.Y));
            if (!(right > left && bottom > top)) return Rectangle.Empty;
            return new Rectangle((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        }

        void Visit(IEnumerable<RenderEntity> nodes, Rectangle? inheritedClip)
        {
            foreach (var entity in nodes)
            {
                if (entity.Texture is not null)
                {
                    EnsureBatch(inheritedClip);
                    DrawEntity(entity);
                }

                var childClip = inheritedClip;
                if (entity.ClipRectangle is { } local)
                {
                    childClip = ScreenClip(entity, local, inheritedClip ?? viewport);
                    if (childClip.Value.Width <= 0 || childClip.Value.Height <= 0)
                        continue;
                }
                Visit(entity.Children, childClip);
            }
        }

        try
        {
            Visit(entities, null);
        }
        finally
        {
            try { Flush(); }
            finally
            {
                device.ScissorRectangle = previousScissor;
                device.RasterizerState = previousRasterizer;
            }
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
            entity.Scale,
            entity.Effects,
            entity.LayerDepth);
    }
    
#if DEBUG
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

