using Microsoft.Xna.Framework;
using mgcore.Scenes;

namespace mgcore.Inspection;

/// <summary>
/// Edits the active scene in the viewport, and creates, saves and loads scene files and entity
/// templates. Available in every game that uses a <see cref="SceneManager"/>.
/// </summary>
[DebugWindow("Scene editor", Dynamic = true)]
public sealed class SceneEditorWindow : IDebugWindow
{
    private const string Heading = "#F4C95D";
    private bool _subscribed;

    public void Build(DebugWindowBuilder ui, DebugContext context)
    {
        ui.Label("title", "Scene editor", fontSize: 20, color: Heading);
        if (context.GetGame<Game>().Components.OfType<SceneManager>().FirstOrDefault() is not { } scenes)
        {
            ui.Label("missing", "This game has no SceneManager, so it has no scenes to edit.");
            return;
        }
        if (!_subscribed)
        {
            _subscribed = true;
            // Opening and closing the editor take effect on the next update.
            scenes.ActiveChanged += (_, _) => context.Refresh<SceneEditorWindow>();
            scenes.Editor.EnabledChanged += () => context.Refresh<SceneEditorWindow>();
        }

        BuildFiles(ui, scenes.SceneEditor);
        ui.Separator("viewport-line");
        BuildViewport(ui, scenes.Editor);
    }

    private static void BuildFiles(DebugWindowBuilder ui, SceneEditor editor)
    {
        if (!editor.IsOpen)
        {
            ui.Label("help", "Scene files are edited on their own canvas, apart from the running game.", fontSize: 12);
            ui.Button("open", "Open canvas", editor.Open);
            return;
        }

        ui.Label("current", editor.Current is { } current ? $"Editing \"{current}\"" : "Editing a new scene");
        if (editor.PreviousScene is { } previous) ui.Button("close", $"Back to {previous}", editor.Close);

        ui.TextInput("name", "Name", editor.Name, text => editor.Name = text, placeholder: "Level1", maxLength: SceneEditor.MaxNameLength);
        ui.Row("save-row", row =>
        {
            row.Button("save", "Save", editor.Save);
            row.Button("new", "New", editor.New);
        });
        if (editor.Message is { } message) ui.Label("message", message, fontSize: 12, color: "#9AA4B2");

        var saved = editor.SavedScenes;
        ui.Select("scenes", "Saved scenes", saved, saved.IndexOf(editor.SelectedScene ?? ""), index => editor.SelectedScene = saved[index]);
        if (editor.SelectedScene is { } selected && saved.Contains(selected))
            ui.Button("load", $"Load {selected}", () => editor.Load(selected));

        ui.Separator("entities-line");
        BuildEntities(ui, editor);

        if (editor.Question is { } question)
            ui.ConfirmDialog("question", question.Text, question.Detail, question.ConfirmText, editor.Confirm, editor.Cancel);
    }

    private static void BuildEntities(DebugWindowBuilder ui, SceneEditor editor)
    {
        ui.Label("entities-title", "Entities", fontSize: 16, color: Heading);
        var templates = editor.Templates;
        ui.Select("templates", "Add copy of template", templates, templates.IndexOf(editor.SelectedTemplate ?? ""),
            index => editor.SelectedTemplate = templates[index]);
        if (editor.SelectedTemplate is { } template && templates.Contains(template))
            ui.Button("add-template", $"Add {template}", () => editor.AddTemplate(template));

        var textures = editor.Textures;
        ui.Select("textures", "Add entity with texture", textures, textures.IndexOf(editor.SelectedTexture ?? ""),
            index => editor.SelectedTexture = textures[index]);
        if (editor.SelectedTexture is { } texture && textures.Contains(texture))
            ui.Button("add", $"Add {texture}", () => editor.AddEntity(texture));

        ui.TextInput("template-name", "Template name", editor.TemplateName, text => editor.TemplateName = text,
            placeholder: "Tree", maxLength: SceneEditor.MaxNameLength);
        ui.Row("save-template-row", row =>
        {
            row.Button("save-canvas-template", "Save canvas as template", editor.SaveCanvasAsTemplate);
            row.Button("save-template", "Save selection as template", editor.SaveSelectionAsTemplate);
        });
        ui.Label("template-help", "Save canvas keeps everything on it as one entity; save selection keeps only the selected one.", fontSize: 12);
    }

    private static void BuildViewport(DebugWindowBuilder ui, ViewportEditor editor)
    {
        ui.Label("viewport-title", "Viewport", fontSize: 16, color: Heading);
        ui.Checkbox("enabled", "Edit mode (pauses the scene)", editor.Enabled, value => editor.Enabled = value);
        ui.Checkbox("grid", "Show grid", editor.ShowGrid, value => editor.ShowGrid = value);
        ui.IntInput("grid-size", "Grid cell size (world units)", editor.GridSize, value => editor.GridSize = value,
            min: 1, max: ViewportEditor.MaxGridSize);
        ui.Button("reset-view", "Reset pan and zoom", () => Console.WriteLine(editor.ResetView()
            ? "[Viewport editor] View reset: centered, zoom 100%."
            : "[Viewport editor] Turn on edit mode to change the view."));
        ui.Button("delete-selected", "Delete selection", () =>
        {
            if (!editor.DeleteSelected())
                Console.WriteLine("[Viewport editor] Turn on edit mode and select something in this scene to delete it.");
        });
        ui.Label("select", "Click: select (a group as a whole). Drag: move. Ctrl + click or drag: one part of a group.", fontSize: 12);
        ui.Label("shift", "Shift + drag: move the current selection from anywhere.", fontSize: 12);
        ui.Label("delete", "Delete key (click the viewport first) or button: remove the selection and its children. There is no undo.", fontSize: 12);
        ui.Label("view", "Middle drag: pan. Wheel: zoom. Leaving edit mode restores the game's view.", fontSize: 12);
    }
}
