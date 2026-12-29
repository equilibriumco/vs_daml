using System;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Options;
using Microsoft.VisualStudio.Shell;

namespace Equilibrium.Daml.VisualStudio.Options;

/// <summary>
/// The syntax engine chosen on the options page, for editor code that can't wait for the settings
/// store: until the stored value has been read, it is the lexer.
/// </summary>
[Export]
internal sealed class SyntaxEngineSetting
{
    private readonly Task _read = Task.CompletedTask;
    private int _current = (int)SyntaxEngine.Lexer;

    [ImportingConstructor]
    public SyntaxEngineSetting()
        : this(handler => DamlOptions.Saved += handler)
    {
        // Off the UI thread, which is where an editor asks for this first.
        _read = Task.Run(async () => Set((await DamlOptions.GetSettingsAsync()).SyntaxEngine));
        _read.FileAndForget("daml/options/syntaxEngine");
    }

    // Tests pass their own subscription so no VS settings store is needed.
    internal SyntaxEngineSetting(Action<Action<DamlOptions>> subscribe) => subscribe(OnSaved);

    /// <summary>Raised when the engine changed, on whatever thread it was noticed.</summary>
    public event EventHandler? Changed;

    public SyntaxEngine Current => (SyntaxEngine)Volatile.Read(ref _current);

    /// <summary>The engine once the stored value has been read, for code that can wait for it.</summary>
    public async Task<SyntaxEngine> GetAsync()
    {
        await _read.ConfigureAwait(false);
        return Current;
    }

    private void OnSaved(DamlOptions options) => Set(options.SyntaxEngine);

    private void Set(SyntaxEngine engine)
    {
        if (Interlocked.Exchange(ref _current, (int)engine) != (int)engine)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
