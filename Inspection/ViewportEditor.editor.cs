using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using mgcore.Rendering;
using mgcore.Scenes;

namespace mgcore.Inspection;

/// <summary>
/// Edits the active scene with the mouse and keyboard: click to select, drag to move, Delete to
/// remove, middle drag and wheel to move the view. While it is on, the scene's own Update does
/// not run, so neither input nor gameplay reaches the entities being edited. The camera returns
/// to the game's view when editing ends or the scene changes.
/// </summary>
internal sealed class ViewportEditor : IDisposable
{
    internal const int MaxGridSize = 4096;
    private const float DragThreshold = 4;
    private const float ZoomPerNotch = 1.1f;
    private const float WheelNotch = 120;
    private const float MinGridSpacing = 8;

    // Point is where the press landed, in the entity's own space (world or UI).
    private sealed record Drag(Guid Id, bool IsUI, Vector2 Screen, Vector2 Point, Vector2 EntityPosition)
    {
        public bool Moving { get; set; }
    }

    private bool _enabled;
    private int _gridSize = 32;
    private Scene? _scene;
    private Vector2 _gamePosition;
    private float _gameZoom;
    private MouseState _mouse;
    private KeyboardState _keyboard;
    private Drag? _drag;
    private bool _panning;
    private SpriteBatch? _spriteBatch;
    private Texture2D? _pixel;

    internal bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            EnabledChanged?.Invoke();
        }
    }

    internal event Action? EnabledChanged;

    internal bool IsEditing => Enabled && _scene is not null;

    internal bool ShowGrid { get; set; } = true;

    /// <summary>Grid cell size in world units.</summary>
    internal int GridSize
    {
        get => _gridSize;
        set => _gridSize = Math.Clamp(value, 1, MaxGridSize);
    }

    /// <summary>Runs one frame of editing. Returns whether editing replaces the scene's Update.</summary>
    internal bool Update(Scene? active) => Update(active, Mouse.GetState(), Keyboard.GetState());

    internal bool Update(Scene? active, MouseState mouse, KeyboardState keyboard)
    {
        var target = Enabled ? active : null;
        if (!ReferenceEquals(target, _scene))
        {
            End();
            if (target is not null) Begin(target, mouse, keyboard);
        }
        if (_scene is not null) Edit(_scene, mouse, keyboard);
        _mouse = mouse;
        _keyboard = keyboard;
        return Enabled;
    }

    /// <summary>Undoes pan and zoom while editing: centered, zoom 1. Returns false when not editing.</summary>
    internal bool ResetView()
    {
        if (_scene is null) return false;
        _scene.Camera.Reset();
        return true;
    }

    private void Begin(Scene scene, MouseState mouse, KeyboardState keyboard)
    {
        _scene = scene;
        _gamePosition = scene.Camera.Position;
        _gameZoom = scene.Camera.Zoom;
        // Buttons already held and earlier wheel movement are not edits.
        _mouse = mouse;
        _keyboard = keyboard;
    }

    private void End()
    {
        if (_scene is null) return;
        _scene.Camera.Zoom = _gameZoom;
        _scene.Camera.Position = _gamePosition;
        RemoveEditorOnly(_scene.Render);
        _scene = null;
        _drag = null;
        _panning = false;
    }

    private static void RemoveEditorOnly(RenderScene render)
    {
        static void RemoveFrom(RenderEntity entity)
        {
            foreach (var child in entity.Children.ToArray())
            {
                if (child.EditorOnly) entity.RemoveChild(child);
                else RemoveFrom(child);
            }
        }

        var hadSelection = EditorSelection.Find(render) is not null;
        foreach (var root in render.WorldRoots.Concat(render.UIRoots).ToArray())
        {
            if (root.EditorOnly) render.Remove(root);
            else RemoveFrom(root);
        }
        if (hadSelection && EditorSelection.Find(render) is null) EditorSelection.Clear();
    }

    private void Edit(Scene scene, MouseState mouse, KeyboardState keyboard)
    {
        var screen = mouse.Position.ToVector2();
        var viewport = scene.GraphicsDevice.Viewport;
        var inside = new Rectangle(0, 0, viewport.Width, viewport.Height).Contains(mouse.Position);

        UpdateView(scene.Camera, mouse, screen, inside);

        if (mouse.LeftButton == ButtonState.Released) _drag = null;
        else if (_mouse.LeftButton == ButtonState.Released && inside)
            Press(scene, screen,
                keepSelection: keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift),
                selectPart: keyboard.IsKeyDown(Keys.LeftControl) || keyboard.IsKeyDown(Keys.RightControl));
        else if (_drag is not null) Move(scene, _drag, screen);

        if (keyboard.IsKeyDown(Keys.Delete) && _keyboard.IsKeyUp(Keys.Delete)) DeleteSelected();
    }

    private void UpdateView(Camera camera, MouseState mouse, Vector2 screen, bool inside)
    {
        if (mouse.MiddleButton == ButtonState.Released) _panning = false;
        else if (_mouse.MiddleButton == ButtonState.Released) _panning = inside;
        else if (_panning) camera.Pan(screen - _mouse.Position.ToVector2());

        var wheel = mouse.ScrollWheelValue - _mouse.ScrollWheelValue;
        if (wheel != 0 && inside) camera.ZoomAt(MathF.Pow(ZoomPerNotch, wheel / WheelNotch), screen);
    }

    private void Press(Scene scene, Vector2 screen, bool keepSelection, bool selectPart)
    {
        // Shift drags the current selection from anywhere, which reaches containers without a sprite.
        if (!keepSelection)
        {
            var hit = HitTest(scene, screen);
            EditorSelection.Select(selectPart ? hit : OutermostGroup(hit));
        }
        if (EditorSelection.SelectedId is not { } id || scene.Render.FindWithPass(id) is not { } selected) return;
        _drag = new Drag(id, selected.IsUI, screen, ToSpace(scene, screen, selected.IsUI), selected.Entity.Position);
    }

    private void Move(Scene scene, Drag drag, Vector2 screen)
    {
        if (!drag.Moving && Vector2.Distance(screen, drag.Screen) < DragThreshold) return;
        if (scene.Render.Find(drag.Id) is not { } entity)
        {
            _drag = null;
            return;
        }
        drag.Moving = true;
        // Parents only offset their children, so a distance in the pass is the same locally.
        entity.Position = drag.EntityPosition + ToSpace(scene, screen, drag.IsUI) - drag.Point;
    }

    /// <summary>Removes the selected entity and its children. Returns false when not editing or nothing is selected.</summary>
    internal bool DeleteSelected()
    {
        if (_scene?.Render is not { } render || EditorSelection.Find(render) is not { } entity) return false;
        if (entity.Parent is { } parent) parent.RemoveChild(entity);
        else render.Remove(entity);
        _drag = null;
        EditorSelection.Clear();
        return true;
    }

    private static Vector2 ToSpace(Scene scene, Vector2 screen, bool isUI) =>
        isUI ? screen : scene.Camera.ScreenToWorld(screen);

    // Containers without a sprite only hold their children together, so a click takes them as one.
    // Editing aids stay apart from the entity they are attached to.
    private static RenderEntity? OutermostGroup(RenderEntity? entity)
    {
        while (entity?.Parent is { Texture: null } group && group.EditorOnly == entity.EditorOnly) entity = group;
        return entity;
    }

    /// <summary>The topmost sprite under a screen point: UI is drawn over the world, later over earlier.</summary>
    private static RenderEntity? HitTest(Scene scene, Vector2 screen) =>
        Topmost(scene.Render.UIRoots, screen) ??
        Topmost(scene.Render.WorldRoots, scene.Camera.ScreenToWorld(screen));

    // Reverse of the renderer's order: it draws a parent, then its children in sequence.
    private static RenderEntity? Topmost(IReadOnlyList<RenderEntity> entities, Vector2 point)
    {
        for (var i = entities.Count - 1; i >= 0; i--)
        {
            var entity = entities[i];
            var clipped = entity.ClipRectangle is { } clip && !Contains(entity.WorldPosition, clip, point);
            if (!clipped && Topmost(entity.Children, point) is { } child) return child;
            if (entity.Texture is not null && Contains(EntityHighlight.Bounds(entity), point)) return entity;
        }
        return null;
    }

    private static bool Contains(Vector2 position, Rectangle local, Vector2 point) =>
        Contains(new HighlightBounds(position.X + local.X, position.Y + local.Y, local.Width, local.Height), point);

    private static bool Contains(HighlightBounds bounds, Vector2 point) =>
        point.X >= bounds.X && point.X < bounds.X + bounds.Width &&
        point.Y >= bounds.Y && point.Y < bounds.Y + bounds.Height;

    /// <summary>Draws the grid. Call before the scene draws, so its entities cover the lines.</summary>
    internal void DrawGrid(GraphicsDevice device)
    {
        if (_scene is null || !ShowGrid) return;
        _spriteBatch ??= new SpriteBatch(device);
        if (_pixel is null)
        {
            _pixel = new Texture2D(device, 1, 1);
            _pixel.SetData(new[] { Color.White });
        }

        var camera = _scene.Camera;
        // Zoomed out, show every 2nd, 4th, ... line instead of filling the screen.
        float cell = _gridSize;
        while (cell * camera.Zoom < MinGridSpacing) cell *= 2;

        var size = device.Viewport.Bounds.Size;
        var first = camera.ScreenToWorld(Vector2.Zero) / cell;
        var last = camera.ScreenToWorld(size.ToVector2()) / cell;
        // A light line beside a dark one shows on any background color.
        var light = Color.White * 0.25f;
        var dark = Color.Black * 0.25f;

        // Lines are placed in screen space so they stay equally thin at any zoom.
        _spriteBatch.Begin();
        for (var i = (int)MathF.Ceiling(first.X); i <= last.X; i++)
        {
            var x = (int)MathF.Round(camera.WorldToScreen(new Vector2(i * cell, 0)).X);
            _spriteBatch.Draw(_pixel, new Rectangle(x, 0, 1, size.Y), dark);
            _spriteBatch.Draw(_pixel, new Rectangle(x + 1, 0, 1, size.Y), light);
        }
        for (var i = (int)MathF.Ceiling(first.Y); i <= last.Y; i++)
        {
            var y = (int)MathF.Round(camera.WorldToScreen(new Vector2(0, i * cell)).Y);
            _spriteBatch.Draw(_pixel, new Rectangle(0, y, size.X, 1), dark);
            _spriteBatch.Draw(_pixel, new Rectangle(0, y + 1, size.X, 1), light);
        }
        _spriteBatch.End();
    }

    public void Dispose()
    {
        _spriteBatch?.Dispose();
        _pixel?.Dispose();
    }
}
