using System;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Options;
using Equilibrium.Daml.VisualStudio.Editing;
using Equilibrium.Daml.VisualStudio.TreeSitter;
using Microsoft.VisualStudio.Shell;

namespace Equilibrium.Daml.VisualStudio.Options;

/// <summary>
/// The syntax engine chosen on the options page, for editor code that can't wait for the settings
/// store: until the stored value has been read, it is the lexer. It is the lexer as well once syntax
/// trees have failed too often in this session, until the option is set to the lexer and back.
/// </summary>
[Export]
internal sealed class SyntaxEngineSetting
{
    private readonly SyntaxTreeHealth _health;
    private readonly Task _read = Task.CompletedTask;
    private int _current = (int)SyntaxEngine.Lexer;

    [ImportingConstructor]
    public SyntaxEngineSetting()
        : this(handler => DamlOptions.Saved += handler, DamlSyntaxTrees.Health)
    {
        // Off the UI thread, which is where an editor asks for this first.
        _read = Task.Run(async () => Set((await DamlOptions.GetSettingsAsync()).SyntaxEngine));
        _read.FileAndForget("daml/options/syntaxEngine");
    }

    // Tests pass their own subscription so no VS settings store is needed.
    internal SyntaxEngineSetting(Action<Action<DamlOptions>> subscribe, SyntaxTreeHealth health)
    {
        _health = health;
        health.GivenUp += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        subscribe(OnSaved);
    }

    /// <summary>Raised when the engine changed, on whatever thread it was noticed.</summary>
    public event EventHandler? Changed;

    public SyntaxEngine Current => _health.IsGivenUp ? SyntaxEngine.Lexer : Chosen;

    /// <summary>Whether the lexer works in place of the engine that was chosen, after failures.</summary>
    public bool IsSuspended => Chosen != Current;

    private SyntaxEngine Chosen => (SyntaxEngine)Volatile.Read(ref _current);

    /// <summary>The engine once the stored value has been read, for code that can wait for it.</summary>
    public async Task<SyntaxEngine> GetAsync()
    {
        await _read.ConfigureAwait(false);
        return Current;
    }

    private void OnSaved(DamlOptions options)
    {
        if (options.SyntaxEngine == SyntaxEngine.Lexer)
        {
            _health.Reset();
        }
        Set(options.SyntaxEngine);
    }

    private void Set(SyntaxEngine engine)
    {
        if (Interlocked.Exchange(ref _current, (int)engine) != (int)engine)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
