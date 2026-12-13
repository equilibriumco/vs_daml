using System;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Bindings;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Microsoft.Build.Evaluation;
using Microsoft.VisualStudio.ProjectSystem;
using Microsoft.VisualStudio.Threading;

namespace Equilibrium.Daml.VisualStudio.Bindings;

/// <summary>
/// Has Visual Studio evaluate a C# project again when the list of its generated Daml files exists
/// but the project's last evaluation didn't import it. Visual Studio watches only the files an
/// evaluation imported, so a list that was missing then (nothing was built yet, obj was deleted,
/// a Clean of an older package deleted it, or the package itself wasn't restored yet) goes
/// unnoticed when a build writes it, and IntelliSense lacks every binding until the project is
/// reloaded. Looked at after builds and background updates, and when the bindings of a solution
/// are first read. Evaluating again gives IntelliSense the files of the list as it is, but Visual
/// Studio may still not import the list (it goes on holding what it found missing when it first
/// evaluated the project, as after a package cache emptied under it); the project is then evaluated
/// again each time a build wrote the list anew, and the log says once that only a reload ends that.
/// Visual Studio's evaluations leave out private properties, so the list's path comes from public ones.
/// </summary>
[Export]
[PartCreationPolicy(CreationPolicy.Shared)]
internal sealed class GeneratedListImports
{
    private readonly IProjectServiceAccessor _projects;
    private readonly IDamlLogger _logger;
    private readonly MissedLists _missed = new();

    [ImportingConstructor]
    public GeneratedListImports(IProjectServiceAccessor projects, IDamlLogger logger)
    {
        _projects = projects;
        _logger = logger;
    }

    /// <summary>Evaluates again every loaded project configuration that missed its list; returns how many there were.</summary>
    public async Task<int> CatchUpAsync()
    {
        await TaskScheduler.Default;
        var caughtUp = 0;
        foreach (var unconfigured in _projects.GetProjectService().LoadedUnconfiguredProjects.ToList())
        {
            foreach (var configured in unconfigured.LoadedConfiguredProjects.ToList())
            {
                try
                {
                    if (await CatchUpAsync(unconfigured, configured).ConfigureAwait(false))
                    {
                        caughtUp++;
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Unloading or closing meanwhile, or the project system said no; the next build looks again.
                    _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Warning, $"Couldn't look at the evaluation of {unconfigured.FullPath} ({configured.ProjectConfiguration.Name}).", ex);
                }
            }
        }
        return caughtUp;
    }

    private async Task<bool> CatchUpAsync(UnconfiguredProject unconfigured, ConfiguredProject configured)
    {
        var locks = unconfigured.ProjectService.Services.ProjectLockService;
        if (locks is null)
        {
            return false;
        }
        var (list, missed) = await locks.ReadLockAsync(access => WithEvaluationAsync(access.GetProjectAsync, configured, ListOf), CancellationToken.None).ConfigureAwait(false);
        if (list is null)
        {
            return false;
        }
        var project = $"{Path.GetFileName(unconfigured.FullPath)} ({configured.ProjectConfiguration.Name})";
        // Read only for a list the evaluation missed, which is one that exists.
        var written = missed ? File.GetLastWriteTimeUtc(list) : default;
        switch (_missed.Next(list, missed, written))
        {
            case MissedListAction.EvaluateAgain:
                _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Information,
                    $"{project} didn't see {Path.GetFileName(list)}, written after it was last evaluated; evaluating it again so IntelliSense gets the generated C#.");
                break;
            case MissedListAction.EvaluateAgainAndExplain:
                _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Information,
                    $"{project} still doesn't import {Path.GetFileName(list)}: Visual Studio goes on holding what was missing when it first evaluated the project, so it won't notice the list changing. "
                    + "Evaluating the project again now, and after every build that changes the list, so IntelliSense keeps up; to have Visual Studio watch the list itself, unload and reload the project (right-click it > Unload Project, then Reload Project).");
                break;
            case MissedListAction.EvaluateAgainQuietly:
                _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Debug, $"{project}: {Path.GetFileName(list)} changed; evaluating the project again.");
                break;
            default:
                return false;
        }
        // Marked dirty under the write lock, the evaluation is redone when the lock is let go, and
        // the design-time build after it reads the list afresh. The project file itself doesn't change.
        await locks.WriteLockAsync(access => WithEvaluationAsync(access.GetProjectAsync, configured, MarkDirty), CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    // Uses the evaluation under the lock the caller holds. It takes the lock's method rather than the
    // lock and holds the evaluation as a plain Task, so no type here has a field whose layout needs
    // MSBuild: the VSSDK's pkgdef step loads every type of the assembly without MSBuild at hand. It
    // stays on the lock's own context, away from which the project system no longer counts the lock
    // as held.
    private static async Task<T> WithEvaluationAsync<T>(Func<ConfiguredProject, CancellationToken, Task> evaluate, ConfiguredProject configured, Func<Task, T> use)
    {
        var evaluation = evaluate(configured, CancellationToken.None);
        await evaluation.ConfigureAwait(true);
        return use(evaluation);
    }

#pragma warning disable VSTHRD002 // awaited just before: the result is there
    private static (string? List, bool Missed) ListOf(Task evaluation)
    {
        var project = ((Task<Project>)evaluation).Result;
        var list = GeneratedListImport.ListPath(
            project.DirectoryPath,
            project.GetPropertyValue("BaseIntermediateOutputPath"),
            project.GetPropertyValue("MSBuildProjectFile"),
            project.GetPropertyValue("Configuration"),
            project.GetPropertyValue("TargetFramework"));
        return (list, GeneratedListImport.Missed(list, project.Imports.Select(i => i.ImportedProject.FullPath), File.Exists));
    }

    private static bool MarkDirty(Task evaluation)
    {
        ((Task<Project>)evaluation).Result.MarkDirty();
        return true;
    }
#pragma warning restore VSTHRD002
}
