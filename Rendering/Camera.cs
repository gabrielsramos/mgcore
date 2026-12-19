using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace mgcore.Rendering;

/// <summary>
/// 2D camera for the world pass: pans and zooms, no rotation. <see cref="Position"/> is the
/// world point shown at the viewport center. Assign it to <see cref="RenderScene.Camera"/> so
/// the scene's world transform follows it. Input handling belongs to the game or the editor.
/// </summary>
public sealed class Camera
{
    private float _zoom = 1f;
    private float _minZoom = 0.1f;
    private float _maxZoom = 10f;

    /// <summary>Starts centered on the viewport at zoom 1, which is the identity transform.</summary>
    public Camera(int viewportWidth, int viewportHeight)
    {
        Resize(viewportWidth, viewportHeight);
        Position = ViewportSize / 2f;
    }

    public Camera(Viewport viewport) : this(viewport.Width, viewport.Height) { }

    /// <summary>Viewport size in screen pixels.</summary>
    public Vector2 ViewportSize { get; private set; }

    /// <summary>World point shown at the viewport center.</summary>
    public Vector2 Position { get; set; }

    /// <summary>Screen pixels per world unit, clamped to <see cref="MinZoom"/>..<see cref="MaxZoom"/>.</summary>
    public float Zoom
    {
        get => _zoom;
        set => _zoom = Math.Clamp(ValidatePositive(value, nameof(Zoom)), _minZoom, _maxZoom);
    }

    public float MinZoom
    {
        get => _minZoom;
        set
        {
            ValidatePositive(value, nameof(MinZoom));
            if (value > _maxZoom) throw new ArgumentOutOfRangeException(nameof(MinZoom), "MinZoom cannot exceed MaxZoom.");
            _minZoom = value;
            Zoom = _zoom;
        }
    }

    public float MaxZoom
    {
        get => _maxZoom;
        set
        {
            ValidatePositive(value, nameof(MaxZoom));
            if (value < _minZoom) throw new ArgumentOutOfRangeException(nameof(MaxZoom), "MaxZoom cannot be below MinZoom.");
            _maxZoom = value;
            Zoom = _zoom;
        }
    }

    /// <summary>World to screen: center on Position, scale by Zoom, then move to the viewport center.</summary>
    public Matrix Transform =>
        Matrix.CreateTranslation(-Position.X, -Position.Y, 0) *
        Matrix.CreateScale(_zoom, _zoom, 1) *
        Matrix.CreateTranslation(ViewportSize.X / 2f, ViewportSize.Y / 2f, 0);

    public Vector2 WorldToScreen(Vector2 world) => (world - Position) * _zoom + ViewportSize / 2f;

    public Vector2 ScreenToWorld(Vector2 screen) => (screen - ViewportSize / 2f) / _zoom + Position;

    /// <summary>World-space area covered by the viewport, rounded outward to whole units.</summary>
    public Rectangle VisibleArea
    {
        get
        {
            var topLeft = ScreenToWorld(Vector2.Zero);
            var bottomRight = ScreenToWorld(ViewportSize);
            var left = (int)MathF.Floor(topLeft.X);
            var top = (int)MathF.Floor(topLeft.Y);
            return new Rectangle(left, top,
                (int)MathF.Ceiling(bottomRight.X) - left, (int)MathF.Ceiling(bottomRight.Y) - top);
        }
    }

    /// <summary>Moves the content by a screen-space distance, as when dragging the world with the mouse.</summary>
    public void Pan(Vector2 screenDelta) => Position -= screenDelta / _zoom;

    /// <summary>Multiplies the zoom, keeping the world point under <paramref name="screenPoint"/> in place.</summary>
    public void ZoomAt(float factor, Vector2 screenPoint)
    {
        ValidatePositive(factor, nameof(factor));
        var before = ScreenToWorld(screenPoint);
        Zoom = _zoom * factor;
        Position += before - ScreenToWorld(screenPoint);
    }

    /// <summary>Call when the viewport size changes. Keeps Position and Zoom.</summary>
    public void Resize(int viewportWidth, int viewportHeight)
    {
        if (viewportWidth <= 0 || viewportHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportWidth), "The viewport size must be positive.");
        ViewportSize = new Vector2(viewportWidth, viewportHeight);
    }

    /// <summary>Back to the starting view: centered on the viewport at zoom 1.</summary>
    public void Reset()
    {
        Position = ViewportSize / 2f;
        Zoom = 1f;
    }

    private static float ValidatePositive(float value, string name) =>
        float.IsFinite(value) && value > 0 ? value
            : throw new ArgumentOutOfRangeException(name, "Expected a finite value greater than zero.");
}
