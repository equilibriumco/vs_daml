using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// The Daml language in <c>daml_ts.dll</c>, loaded and checked. Everything else here is made from
/// one, so no native function is called before the right library is in the process. The library
/// stays loaded until the process ends; one instance serves every thread.
/// </summary>
public sealed unsafe class DamlGrammar
{
    // What tree_sitter/api.h of the pinned runtime accepts.
    private const uint MinimumAbi = 13;
    private const uint MaximumAbi = 15;

    private const string ModuleName = "daml_ts.dll";
    private const int ErrorBadExeFormat = 193;

    private DamlGrammar(IntPtr language, Version version)
    {
        Language = language;
        Version = version;
    }

    /// <summary>The version of the grammar this assembly's queries belong to, which the library has to have.</summary>
    public static Version ExpectedVersion { get; } = ReadExpectedVersion();

    /// <summary>The grammar's version, as the library states it.</summary>
    public Version Version { get; }

    /// <summary>The language, a constant of the library.</summary>
    internal IntPtr Language { get; }

    /// <summary>Loads the library.</summary>
    /// <param name="libraryPath">The full path of <c>daml_ts.dll</c>.</param>
    /// <exception cref="GrammarLoadException">The library can't be used.</exception>
    public static DamlGrammar Load(string libraryPath)
    {
        if (!Path.IsPathRooted(libraryPath ?? throw new ArgumentNullException(nameof(libraryPath))))
        {
            // A relative path would be looked up in the current folder, which may be the user's project.
            throw new ArgumentException("The path of the library must be a full path.", nameof(libraryPath));
        }
        if (!Environment.Is64BitProcess)
        {
            throw new GrammarLoadException(GrammarLoadFailure.WrongProcess, "The Daml parser is built for x64 processes only.");
        }
        if (!File.Exists(libraryPath))
        {
            throw new GrammarLoadException(GrammarLoadFailure.NotFound, $"'{libraryPath}' doesn't exist.");
        }

        var module = NativeMethods.LoadLibraryExW(libraryPath, IntPtr.Zero, NativeMethods.LoadWithAlteredSearchPath);
        if (module == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new GrammarLoadException(
                error == ErrorBadExeFormat ? GrammarLoadFailure.WrongArchitecture : GrammarLoadFailure.LoadFailed,
                $"Windows couldn't load '{libraryPath}' (error {error}).");
        }
        try
        {
            return Check(module, libraryPath);
        }
        catch
        {
            NativeMethods.FreeLibrary(module);
            throw;
        }
    }

    private static DamlGrammar Check(IntPtr module, string libraryPath)
    {
        // Looked up in this very module, before any call through a DllImport, which goes by name.
        foreach (var export in new[] { nameof(NativeMethods.tree_sitter_daml), nameof(NativeMethods.daml_ts_free), nameof(NativeMethods.ts_parser_parse_with_options) })
        {
            if (NativeMethods.GetProcAddress(module, export) == IntPtr.Zero)
            {
                throw new GrammarLoadException(GrammarLoadFailure.NotTheGrammar, $"'{libraryPath}' has no function {export}.");
            }
        }
        if (NativeMethods.GetModuleHandleW(ModuleName) != module)
        {
            throw new GrammarLoadException(GrammarLoadFailure.AnotherCopyLoaded, $"Another {ModuleName} than '{libraryPath}' is loaded in this process.");
        }

        var language = NativeMethods.tree_sitter_daml();
        var abi = NativeMethods.ts_language_abi_version(language);
        if (abi is < MinimumAbi or > MaximumAbi)
        {
            throw new GrammarLoadException(GrammarLoadFailure.IncompatibleAbi, $"The grammar has ABI {abi}; {MinimumAbi} to {MaximumAbi} are supported.");
        }
        var metadata = NativeMethods.ts_language_metadata(language);
        var version = metadata is null ? new Version(0, 0, 0) : new Version(metadata[0], metadata[1], metadata[2]);
        if (version != ExpectedVersion)
        {
            throw new GrammarLoadException(GrammarLoadFailure.VersionMismatch, $"The grammar has version {version}, expected {ExpectedVersion}.");
        }
        return new DamlGrammar(language, version);
    }

    private static Version ReadExpectedVersion()
    {
        // The grammar's own tree-sitter.json, where the version stands once.
        var match = Regex.Match(EmbeddedFile.Read("tree-sitter.json"), "\"version\"\\s*:\\s*\"(\\d+\\.\\d+\\.\\d+)\"");
        return new Version(match.Groups[1].Value);
    }
}
