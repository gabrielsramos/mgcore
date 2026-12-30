using Microsoft.Xna.Framework;
#if DEBUG
using mgcore.Inspection;
#endif

namespace mgcore.Rendering;

/// <summary>Game-thread-owned roots. Descendants belong to the scene through their roots.</summary>
public sealed class RenderScene : IDisposable
{
#if DEBUG
    private SceneInspectionBridge? _inspection;
    private bool _inspectionInitialized;
    private bool _ownsInspection;
#endif
    private bool _disposed;

    private readonly List<RenderEntity> _worldRoots = new();
    private readonly List<RenderEntity> _uiRoots = new();
    public IReadOnlyList<RenderEntity> WorldRoots => _worldRoots.AsReadOnly();
    public IReadOnlyList<RenderEntity> UIRoots => _uiRoots.AsReadOnly();
    private Matrix _worldTransform = Matrix.Identity;

    /// <summary>When set, the world pass follows this camera's transform.</summary>
    public Camera? Camera { get; set; }

    /// <summary>
    /// Transform for the world pass. Follows <see cref="Camera"/> when one is set; setting it
    /// directly then throws, so the two cannot disagree.
    /// </summary>
    public Matrix WorldTransform
    {
        get => Camera?.Transform ?? _worldTransform;
        set
        {
            if (Camera is not null)
                throw new InvalidOperationException("WorldTransform follows Camera; clear Camera to set it directly.");
            _worldTransform = value;
        }
    }

    public void AddWorld(RenderEntity root) => Add(root, _worldRoots);
    public void AddUI(RenderEntity root) => Add(root, _uiRoots);
    private void Add(RenderEntity root, List<RenderEntity> roots)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(root);
        if (root.Parent is not null)
            throw new ArgumentException("Only parentless entities can be scene roots.", nameof(root));
        if (_worldRoots.Contains(root) || _uiRoots.Contains(root))
            throw new ArgumentException("Entity is already a root in this scene.", nameof(root));
        roots.Add(root);
    }
    public bool Remove(RenderEntity root)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _worldRoots.Remove(root) || _uiRoots.Remove(root);
    }
    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _worldRoots.Clear();
        _uiRoots.Clear();
    }

    /// <summary>The entity with this ID among the world, then UI, roots and their descendants.</summary>
    public RenderEntity? Find(Guid id) => FindWithPass(id)?.Entity;

    internal (RenderEntity Entity, bool IsUI)? FindWithPass(Guid id)
    {
        static RenderEntity? Search(IEnumerable<RenderEntity> entities, Guid id)
        {
            foreach (var entity in entities)
            {
                if (entity.Id == id) return entity;
                if (Search(entity.Children, id) is { } child) return child;
            }
            return null;
        }
        if (Search(_worldRoots, id) is { } world) return (world, false);
        if (Search(_uiRoots, id) is { } ui) return (ui, true);
        return null;
    }

#if DEBUG
    // The outline is drawn only while the interface is connected.
    internal (RenderEntity Entity, bool IsUI)? GetInspectionSelection() =>
        _inspection is not null && EditorSelection.SelectedId is { } id ? FindWithPass(id) : null;

    // Called by the renderer on the game thread after a successful scene draw.
    internal void PublishInspection()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_inspectionInitialized)
        {
            _inspection = SceneInspectionBridge.Hosted ?? SceneInspectionBridge.FromEnvironment();
            _ownsInspection = _inspection is not null && !ReferenceEquals(_inspection, SceneInspectionBridge.Hosted);
            _inspectionInitialized = true;
        }
        // Covers games that call game.Run directly, without the host's Update dispatch.
        EditorSelection.DispatchChanged();
        _inspection?.Publish(this);
    }

#endif

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
#if DEBUG
        if (_ownsInspection) _inspection?.Dispose();
        _inspection = null;
#endif
    }

    internal void ValidateRoots()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_worldRoots.Concat(_uiRoots).Any(root => root.Parent is not null))
            throw new InvalidOperationException("Remove a scene root before making it a child.");
    }
}






