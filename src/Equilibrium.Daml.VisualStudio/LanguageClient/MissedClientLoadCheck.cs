using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.LanguageServer.Hosting;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Task = System.Threading.Tasks.Task;

namespace Equilibrium.Daml.VisualStudio.LanguageClient;

/// <summary>
/// Runs <see cref="MissedClientLoad"/> against Visual Studio when the package comes up: the open
/// documents are the running document table's, and the load is asked of the language client broker.
/// </summary>
internal static class MissedClientLoadCheck
{
    /// <summary>Starts the check; nothing waits for it.</summary>
    public static void Start(IComponentModel componentModel, IDamlLogger logger, JoinableTaskFactory joinableTaskFactory, CancellationToken cancellationToken)
    {
        joinableTaskFactory.RunAsync(async () =>
        {
            try
            {
                await TaskScheduler.Default;
                var client = componentModel.GetService<DamlLanguageClient>();
                var broker = componentModel.GetService<ILanguageClientBroker>();
                var check = new MissedClientLoad(
                    () => client.LoadedByVisualStudio,
                    token => DamlDocumentOpenAsync(joinableTaskFactory, token),
                    () => broker.LoadAsync(new Metadata(), client),
                    logger,
                    TimeProvider.System);
                await check.RunAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Visual Studio is closing.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.Log(DamlLogCategory.LanguageServer, DamlLogLevel.Warning,
                    "Couldn't check whether Visual Studio loaded the language client; if the language server doesn't start, open another Daml file.", ex);
            }
        }).FileAndForget("daml/languageClient/missedLoad");
    }

    private static async Task<bool> DamlDocumentOpenAsync(JoinableTaskFactory joinableTaskFactory, CancellationToken cancellationToken)
    {
        await joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        return new RunningDocumentTable(ServiceProvider.GlobalProvider)
            .Any(document => document.Moniker is { } path && path.EndsWith(".daml", StringComparison.OrdinalIgnoreCase));
    }

    // What the client's ContentType attribute tells the broker when it finds the client by itself.
    private sealed class Metadata : ILanguageClientMetadata
    {
        public string? ClientName => null;

        public IEnumerable<string> ContentTypes { get; } = [DamlContentDefinition.ContentTypeName];
    }
}
