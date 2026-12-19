namespace mgcore.IO;

/// <summary>Locates the game's source project, for tools that read or write source files.</summary>
public static class ProjectPaths
{
    /// <summary>Set by mg-interface to the folder that holds the game's .csproj.</summary>
    public const string ProjectDirectoryVariable = "MG_INTERFACE_PROJECT_DIR";

    private static readonly Lazy<string?> Found = new(Find);

    /// <summary>
    /// The folder that holds the game's .csproj, or null when the game is not running from a
    /// source checkout (for example a shipped build). Uses <see cref="ProjectDirectoryVariable"/>
    /// when set, otherwise the nearest folder above the executable that contains a .csproj.
    /// </summary>
    public static string? ProjectDirectory => Found.Value;

    private static string? Find()
    {
        var configured = Environment.GetEnvironmentVariable(ProjectDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
            return Path.GetFullPath(configured);

        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (folder.EnumerateFiles("*.csproj").Any())
                return folder.FullName;
        }
        return null;
    }
}
