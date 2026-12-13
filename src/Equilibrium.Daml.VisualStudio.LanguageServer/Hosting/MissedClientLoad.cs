using System;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Logging;

namespace Equilibrium.Daml.VisualStudio.LanguageServer.Hosting;

/// <summary>
/// Has Visual Studio load the language client when it should have and didn't. Visual Studio loads
/// a client as a document of its content type opens, normally before the extension itself is up.
/// Since 18.14 it misses a document that opens in the first seconds after it starts (a tab it
/// restores, a file it was started with) and never looks at it again, so nothing starts the server
/// until another Daml file opens. Run once when the extension comes up: after a moment, a client
/// still not loaded while a Daml document is open is asked for.
/// </summary>
public sealed class MissedClientLoad
{
    private static readonly TimeSpan DefaultGrace = TimeSpan.FromSeconds(3);

    private readonly Func<bool> _loaded;
    private readonly Func<CancellationToken, Task<bool>> _damlDocumentOpen;
    private readonly Func<Task> _load;
    private readonly IDamlLogger _logger;
    private readonly TimeProvider _time;
    private readonly TimeSpan _grace;

    /// <summary>Creates the check.</summary>
    /// <param name="loaded">Whether Visual Studio has loaded the client.</param>
    /// <param name="damlDocumentOpen">Whether a Daml document is open.</param>
    /// <param name="load">Asks Visual Studio to load the client.</param>
    /// <param name="logger">Where the load asked for is noted.</param>
    /// <param name="time">The clock the wait runs on.</param>
    /// <param name="grace">How long Visual Studio gets to load the client by itself; three seconds by default.</param>
    public MissedClientLoad(
        Func<bool> loaded,
        Func<CancellationToken, Task<bool>> damlDocumentOpen,
        Func<Task> load,
        IDamlLogger logger,
        TimeProvider time,
        TimeSpan? grace = null)
    {
        _loaded = loaded ?? throw new ArgumentNullException(nameof(loaded));
        _damlDocumentOpen = damlDocumentOpen ?? throw new ArgumentNullException(nameof(damlDocumentOpen));
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _grace = grace ?? DefaultGrace;
    }

    /// <summary>Waits, looks, and asks for the load if it was missed; whether it asked.</summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        await _time.Delay(_grace, cancellationToken).ConfigureAwait(false);
        if (_loaded() || !await _damlDocumentOpen(cancellationToken).ConfigureAwait(false) || _loaded())
        {
            return false;
        }
        _logger.Log(DamlLogCategory.LanguageServer, DamlLogLevel.Information,
            "Visual Studio didn't load the language client for the open Daml document; asking it to.");
        await _load().ConfigureAwait(false);
        return true;
    }
}
