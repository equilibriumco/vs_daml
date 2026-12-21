using System.IO;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>The grammar's files this assembly carries.</summary>
internal static class EmbeddedFile
{
    public static string Read(string name)
    {
        using var stream = typeof(EmbeddedFile).Assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"The assembly doesn't carry {name}.", name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
