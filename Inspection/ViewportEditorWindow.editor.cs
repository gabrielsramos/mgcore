using Microsoft.Xna.Framework;
using mgcore.Scenes;

namespace mgcore.Inspection;

/// <summary>Turns viewport editing on and off. Available in every game that uses a <see cref="SceneManager"/>.</summary>
[DebugWindow("Viewport editor")]
public sealed class ViewportEditorWindow : IDebugWindow
{
    public void Build(DebugWindowBuilder ui, DebugContext context)
    {
        ui.Label("title", "Viewport editor", fontSize: 20, color: "#F4C95D");
        if (context.GetGame<Game>().Components.OfType<SceneManager>().FirstOrDefault() is not { } scenes)
        {
            ui.Label("missing", "This game has no SceneManager, so there is no scene to edit.");
            return;
        }
        var editor = scenes.Editor;

        ui.Checkbox("enabled", "Edit mode (pauses the scene)", editor.Enabled, value => editor.Enabled = value);
        ui.Space("gap", 8);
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
        ui.Separator("line");
        ui.Label("select", "Click: select. Drag: move.", fontSize: 12);
        ui.Label("shift", "Shift + drag: move the current selection from anywhere.", fontSize: 12);
        ui.Label("delete", "Delete key (click the viewport first) or button: remove the selection and its children. There is no undo.", fontSize: 12);
        ui.Label("view", "Middle drag: pan. Wheel: zoom. Leaving edit mode restores the game's view.", fontSize: 12);
    }
}
