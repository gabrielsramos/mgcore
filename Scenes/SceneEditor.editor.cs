using System.Text.Json;
using System.Text.RegularExpressions;
using mgcore.Inspection;
using mgcore.IO;
using mgcore.Rendering;
using mgcore.Serialization;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace mgcore.Scenes;

/// <summary>
/// Creates, saves and loads scene files in the game's project folder, editing them in
/// <see cref="EditorScene"/>. The first save of a scene also writes a script stub for it.
/// </summary>
internal sealed partial class SceneEditor
{
    internal const int MaxNameLength = 64;

    private readonly SceneManager _scenes;
    private readonly List<string> _warnings = new();
    private EntitySerializer? _serializer;
    // The canvas as last saved or loaded; compared with its current state to find unsaved changes.
    private string? _baseline;
    // Loading skipped something that saving over the file would remove.
    private bool _incomplete;

    internal SceneEditor(SceneManager scenes)
    {
        _scenes = scenes;
        // However the canvas is left, the scene that follows should run.
        scenes.ActiveChanged += (previous, _) =>
        {
            if (previous is not EditorScene) return;
            Question = null;
            scenes.Editor.Enabled = false;
        };
    }

    /// <summary>A question for the user. <see cref="Confirm"/> runs its action; <see cref="Cancel"/> drops it.</summary>
    internal sealed record PendingQuestion(string Text, string Detail, string ConfirmText, Action Action);

    internal PendingQuestion? Question { get; private set; }

    /// <summary>The name to save under.</summary>
    internal string Name { get; set; } = "";
    internal string? SelectedScene { get; set; }
    internal string? SelectedTexture { get; set; }

    /// <summary>The scene file being edited, or null for one that has not been saved.</summary>
    internal string? Current { get; private set; }

    /// <summary>The result of the last action.</summary>
    internal string? Message { get; private set; }

    internal bool IsOpen => _scenes.Active is EditorScene;

    /// <summary>The scene the editor was opened from.</summary>
    internal string? PreviousScene { get; private set; }

    private RenderScene Canvas => _scenes.EditorScene.Render;

    private EntitySerializer Serializer => _serializer ??= _scenes.CreateSerializer(_warnings.Add);

    /// <summary>Names of the scene files in the project folder.</summary>
    internal string[] SavedScenes => _scenes.SceneFiles;

    /// <summary>Names of the textures in the game's content project.</summary>
    internal string[] Textures => ProjectPaths.ProjectDirectory is { } project
        ? ContentProject.Textures(Path.Combine(project, _scenes.Game.Content.RootDirectory)).ToArray() : [];

    internal void Open()
    {
        if (IsOpen) return;
        PreviousScene = _scenes.Active?.Name;
        _baseline ??= Snapshot();
        _scenes.SwitchToEditor();
        _scenes.Editor.Enabled = true;
    }

    /// <summary>Returns to the scene the editor was opened from. The canvas keeps its contents.</summary>
    internal void Close()
    {
        if (IsOpen && PreviousScene is not null) _scenes.Switch(PreviousScene);
    }

    internal void Confirm()
    {
        var question = Question;
        Question = null;
        question?.Action();
    }

    internal void Cancel() => Question = null;

    /// <summary>Adds an entity that shows a texture to the middle of the view, and selects it.</summary>
    internal void AddEntity(string texture)
    {
        try
        {
            var entity = new RenderEntity
            {
                DebugName = Path.GetFileName(texture),
                Texture = _scenes.Game.Content.Load<Texture2D>(texture),
                Position = _scenes.EditorScene.Camera.Position
            };
            Canvas.AddWorld(entity);
            EditorSelection.Select(entity);
        }
        catch (ContentLoadException error)
        {
            Report($"Could not load the texture \"{texture}\": {error.Message}");
        }
    }

    internal void New() => AskToDiscard("Start a new scene?", "Discard and start new", () =>
    {
        Replace(null, null);
        Name = "";
        Report("Started a new scene.");
    });

    internal void Load(string name) => AskToDiscard($"Load \"{name}\"?", "Discard and load", () => LoadFile(name));

    private void LoadFile(string name)
    {
        if (_scenes.SceneFilesFolder is not { } folder)
        {
            Report(NoProject);
            return;
        }

        LoadedScene loaded;
        _warnings.Clear();
        try { loaded = Serializer.ToRuntime(EntitySerializer.DeserializeScene(File.ReadAllText(FileFor(folder, name)))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Report($"Could not load \"{name}\": {error.Message}");
            return;
        }
        var incomplete = _warnings.Count > 0;
        Replace(name, loaded);
        _incomplete = incomplete;
        Name = name;
        Report(incomplete ? $"Loaded \"{name}\", but parts of it are missing (see the console)." : $"Loaded \"{name}\".");
    }

    /// <summary>Saves the canvas as <see cref="Name"/>.</summary>
    internal void Save()
    {
        var name = Name.Trim();
        if (_scenes.SceneFilesFolder is not { } folder)
        {
            Report(NoProject);
            return;
        }
        if (!IsValidName(name))
        {
            Report("Use a name that starts with a letter and has only letters, digits and _.");
            return;
        }

        // Windows file names ignore case, so keep the spelling the file already has.
        var isCurrent = string.Equals(name, Current, StringComparison.OrdinalIgnoreCase);
        if (isCurrent) name = Current!;
        if (!isCurrent && File.Exists(FileFor(folder, name)))
            Report($"\"{name}\" already exists. Load it to change it, or use another name.");
        else if (_incomplete && isCurrent)
            Question = new PendingQuestion($"Save \"{name}\" without its missing parts?",
                "Some textures or components could not be loaded. Saving removes them from the file.",
                "Save anyway", () => SaveFile(folder, name));
        else SaveFile(folder, name);
    }

    private void SaveFile(string folder, string name)
    {
        var file = FileFor(folder, name);
        var isNew = !File.Exists(file);
        try
        {
            _warnings.Clear();
            var json = EntitySerializer.Serialize(Serializer.ToData(name, Canvas));
            var dropped = _warnings.Count > 0;
            LogWarnings();
            Directory.CreateDirectory(folder);
            // Replace the file in one step, so a failed write cannot damage the saved scene.
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, file, overwrite: true);

            Current = Name = SelectedScene = name;
            _incomplete = false;
            _baseline = Snapshot();
            _scenes.SceneFileSaved(name, isNew);
            var message = $"Saved \"{name}\"{(dropped ? ", but not everything could be stored (see the console)" : "")}.";
            // The scene is safely stored by now; a stub problem is reported without hiding that.
            string? stub;
            try { stub = WriteScript(name, isNew); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                stub = $"Its script could not be written: {error.Message}";
            }
            Report(stub is null ? message : $"{message} {stub}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Report($"Could not save \"{name}\": {error.Message}");
        }
    }

    private const string NoProject = "The game's project folder was not found, so scenes cannot be saved or loaded.";

    /// <summary>Writes the scene's class unless one exists. Returns what to tell the user, or null for nothing.</summary>
    private string? WriteScript(string name, bool isNewScene)
    {
        if (_scenes.HasSceneClass(name))
            return isNewScene ? $"A scene class named \"{name}\" already exists; it needs [SceneData(\"{name}\")] to use this file." : null;

        var className = name.Length > "Scene".Length && name.EndsWith("Scene", StringComparison.Ordinal) ? name : name + "Scene";
        var gameType = _scenes.Game.GetType();
        var folders = _scenes.ScriptsFolder.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var space = string.Join('.', folders.Select(ToIdentifier).Prepend(gameType.Namespace).Where(part => !string.IsNullOrEmpty(part)));
        var folder = Path.Combine([ProjectPaths.ProjectDirectory!, .. folders]);
        var file = Path.Combine(folder, className + ".cs");
        if (File.Exists(file) || gameType.Assembly.GetType(space.Length > 0 ? $"{space}.{className}" : className) is not null)
            return isNewScene ? $"{className} already exists and was not changed; it needs [SceneData(\"{name}\")] to use this file." : null;

        Directory.CreateDirectory(folder);
        File.WriteAllText(file, $$"""
            using Microsoft.Xna.Framework;
            using mgcore.Scenes;
            {{(space.Length > 0 ? $"\nnamespace {space};\n" : "")}}
            /// <summary>Entities come from {{name}}{{SceneManager.SceneFileExtension}}. Generated once; this file is yours to edit.</summary>
            [SceneData("{{name}}")]
            public sealed class {{className}} : Scene
            {
                /// <summary>Runs once, after the saved entities are in the scene.</summary>
                protected override void Load()
                {
                }

                protected override void Update(GameTime gameTime)
                {
                }
            }

            """);
        return $"Created {Path.GetRelativePath(ProjectPaths.ProjectDirectory!, file)}; restart the game to run it.";
    }

    private void Replace(string? name, LoadedScene? contents)
    {
        EditorSelection.Clear();
        Canvas.Clear();
        contents?.AddTo(Canvas);
        LogWarnings();
        Current = name;
        _incomplete = false;
        _baseline = Snapshot();
        _scenes.Editor.ResetView();
    }

    /// <summary>Runs the action, after asking when it would lose unsaved changes.</summary>
    private void AskToDiscard(string question, string confirmText, Action action)
    {
        if (Snapshot() is { } now && now == _baseline) action();
        else Question = new PendingQuestion(question, "The scene has unsaved changes, which will be lost.", confirmText, action);
    }

    // Null when an entity cannot be serialized, which counts as unsaved.
    private string? Snapshot()
    {
        var reported = _warnings.Count;
        try { return EntitySerializer.Serialize(Serializer.ToData("", Canvas)); }
        catch (InvalidOperationException) { return null; }
        finally { _warnings.RemoveRange(reported, _warnings.Count - reported); }
    }

    private void Report(string message)
    {
        Message = message;
        Console.WriteLine($"[Scene editor] {message}");
    }

    private void LogWarnings()
    {
        foreach (var warning in _warnings) Console.Error.WriteLine($"[Scene editor] {warning}");
        _warnings.Clear();
    }

    private static string FileFor(string folder, string name) => Path.Combine(folder, name + SceneManager.SceneFileExtension);

    // The name becomes a file name and part of a class name.
    private static bool IsValidName(string name) =>
        name.Length <= MaxNameLength && ValidName().IsMatch(name) && !DeviceName().IsMatch(name);

    private static string ToIdentifier(string folder)
    {
        var name = InvalidIdentifierCharacter().Replace(folder, "_");
        return char.IsDigit(name[0]) ? "_" + name : name;
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]*\z")]
    private static partial Regex ValidName();

    // Windows reserves these, even with an extension.
    [GeneratedRegex(@"\A(CON|PRN|AUX|NUL|COM\d|LPT\d)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex InvalidIdentifierCharacter();
}

/// <summary>
/// The blank scene that <see cref="SceneEditor"/> edits. Game scenes create entities in code,
/// so saving one of those would store its generated entities too.
/// </summary>
internal sealed class EditorScene : Scene
{
    // Not a valid scene file name, so no saved scene can clash with it.
    internal const string Key = "Scene editor";
}

/// <summary>Shows a scene file whose class does not exist or has not been compiled yet.</summary>
internal sealed class FileScene : Scene
{
}
