using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Equilibrium.Daml.VisualStudio.Core.Bindings;

/// <summary>
/// Whether a project's evaluation missed the list of its generated Daml files. The package names
/// the list's path in every evaluation, file or no file, and imports it only when it exists; Visual
/// Studio then watches only the files an evaluation imported. A list that exists now but isn't
/// among the imports was written after that evaluation, and IntelliSense won't see it until the
/// project is evaluated again.
/// </summary>
public static class GeneratedListImport
{
    /// <summary>Whether the list at <paramref name="listPath"/> exists but isn't among <paramref name="imports"/>.</summary>
    /// <param name="listPath">The list's path as the evaluation named it; empty for a project that names none.</param>
    /// <param name="imports">The full paths of the files the evaluation imported.</param>
    /// <param name="exists">Whether a file exists.</param>
    public static bool Missed(string? listPath, IEnumerable<string> imports, Func<string, bool> exists)
    {
        if (imports is null)
        {
            throw new ArgumentNullException(nameof(imports));
        }
        if (exists is null)
        {
            throw new ArgumentNullException(nameof(exists));
        }
        if (string.IsNullOrWhiteSpace(listPath) || !exists(listPath!))
        {
            return false;
        }
        var list = Normalize(listPath!);
        return !imports.Any(i => string.Equals(Normalize(i), list, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Where the package keeps the list of a project's generated files for one configuration and
    /// target framework, <c>obj\daml\&lt;project file&gt;.&lt;configuration&gt;.&lt;framework&gt;.g.props</c>,
    /// from public properties: Visual Studio's evaluations leave out private ones, the package's own
    /// path among them. Null without a target framework, as in the outer evaluation of a project
    /// with several.
    /// </summary>
    /// <param name="projectDirectory">The project's folder.</param>
    /// <param name="baseIntermediateOutputPath"><c>BaseIntermediateOutputPath</c>, relative to the project or full.</param>
    /// <param name="projectFile"><c>MSBuildProjectFile</c>, the project's file name.</param>
    /// <param name="configuration"><c>Configuration</c>.</param>
    /// <param name="targetFramework"><c>TargetFramework</c>.</param>
    public static string? ListPath(string? projectDirectory, string? baseIntermediateOutputPath, string? projectFile, string? configuration, string? targetFramework)
    {
        if (string.IsNullOrWhiteSpace(projectDirectory) || string.IsNullOrWhiteSpace(baseIntermediateOutputPath) || string.IsNullOrWhiteSpace(projectFile)
            || string.IsNullOrWhiteSpace(configuration) || string.IsNullOrWhiteSpace(targetFramework))
        {
            return null;
        }
        return Path.GetFullPath(Path.Combine(projectDirectory!, baseIntermediateOutputPath!, "daml", $"{projectFile}.{configuration}.{targetFramework}.g.props"));
    }

    private static string Normalize(string path) => path.Replace('/', Path.DirectorySeparatorChar);
}

/// <summary>What to do about a list an evaluation missed.</summary>
public enum MissedListAction
{
    /// <summary>Nothing: the list was seen, or the project was evaluated again for the list as it is.</summary>
    None,

    /// <summary>Have the project evaluated again.</summary>
    EvaluateAgain,

    /// <summary>
    /// Evaluating again didn't make Visual Studio import the list, and the list was written anew
    /// since: have the project evaluated again, and say why this goes on until a reload.
    /// </summary>
    EvaluateAgainAndExplain,

    /// <summary>The same, after it was explained: have the project evaluated again.</summary>
    EvaluateAgainQuietly,
}

/// <summary>
/// Keeps track of the lists evaluations missed. A project that missed its list is evaluated again,
/// which gives IntelliSense the files the list names now, whether or not the new evaluation imports
/// the list. Visual Studio may go on holding what it found missing, as after a package cache
/// emptied under it: its evaluations then never import the list, nothing tells it that a build
/// wrote the list anew, and IntelliSense would stay where the last evaluation left it. So such a
/// project is evaluated again each time its list was written since the last time, with the reason
/// given once. A list that is seen again is forgotten. Thread-safe.
/// </summary>
public sealed class MissedLists
{
    private readonly Dictionary<string, (DateTime Written, bool Explained)> _missed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What to do now that the evaluation did or didn't miss <paramref name="list"/>.</summary>
    /// <param name="list">The list's path.</param>
    /// <param name="missed">Whether the evaluation missed it.</param>
    /// <param name="written">When the list was last written.</param>
    public MissedListAction Next(string list, bool missed, DateTime written)
    {
        if (list is null)
        {
            throw new ArgumentNullException(nameof(list));
        }
        lock (_missed)
        {
            if (!missed)
            {
                _missed.Remove(list);
                return MissedListAction.None;
            }
            if (!_missed.TryGetValue(list, out var last))
            {
                _missed[list] = (written, false);
                return MissedListAction.EvaluateAgain;
            }
            if (written <= last.Written)
            {
                return MissedListAction.None;
            }
            _missed[list] = (written, true);
            return last.Explained ? MissedListAction.EvaluateAgainQuietly : MissedListAction.EvaluateAgainAndExplain;
        }
    }
}
