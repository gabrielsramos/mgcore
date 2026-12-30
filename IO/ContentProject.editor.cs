namespace mgcore.IO;

/// <summary>Reads the game's MonoGame content project (.mgcb), for tools that list its assets.</summary>
internal static class ContentProject
{
    /// <summary>
    /// Names of the textures built by the .mgcb files in a folder, as passed to
    /// ContentManager.Load (for example "balls/green").
    /// </summary>
    internal static IReadOnlyList<string> Textures(string folder)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder)) return [];
        foreach (var project in Directory.EnumerateFiles(folder, "*.mgcb"))
        {
            // The processor applies to the /build lines after it.
            var isTexture = false;
            foreach (var line in File.ReadLines(project).Select(line => line.Trim()))
            {
                if (line.StartsWith("/processor:", StringComparison.OrdinalIgnoreCase))
                    isTexture = line["/processor:".Length..] == "TextureProcessor";
                else if (isTexture && line.StartsWith("/build:", StringComparison.OrdinalIgnoreCase))
                {
                    // "source" or "source;destination"
                    var asset = line["/build:".Length..].Split(';')[^1];
                    names.Add(Path.ChangeExtension(asset, null).Replace('\\', '/'));
                }
            }
        }
        return names.ToArray();
    }
}
