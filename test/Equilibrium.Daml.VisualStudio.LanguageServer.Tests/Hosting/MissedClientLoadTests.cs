using System;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.TestHelpers;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.LanguageServer.Hosting;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.LanguageServer.Tests.Hosting;

public sealed class MissedClientLoadTests
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);

    private readonly FakeTimeProvider _time = new();
    private bool _loaded;
    private bool _documentOpen = true;
    private int _asked;

    private MissedClientLoad Check() => new(
        () => _loaded,
        _ => Task.FromResult(_documentOpen),
        () =>
        {
            _asked++;
            return Task.CompletedTask;
        },
        NullDamlLogger.Instance,
        _time,
        Grace);

    [Fact, Trait("Category", "Unit")]
    public async Task A_client_Visual_Studio_never_loaded_for_an_open_Daml_document_is_asked_for_once()
    {
        var running = Check().RunAsync(CancellationToken.None);
        _time.Advance(Grace);

        (await running).ShouldBeTrue();
        _asked.ShouldBe(1);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Nothing_is_asked_before_Visual_Studio_had_its_time()
    {
        var running = Check().RunAsync(CancellationToken.None);
        _time.Advance(Grace - TimeSpan.FromMilliseconds(1));
        await Task.Yield();

        running.IsCompleted.ShouldBeFalse();
        _asked.ShouldBe(0);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        await running;
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_client_Visual_Studio_loaded_meanwhile_is_left_alone()
    {
        var running = Check().RunAsync(CancellationToken.None);
        _loaded = true;
        _time.Advance(Grace);

        (await running).ShouldBeFalse();
        _asked.ShouldBe(0);
    }

    // The package also loads for a Daml file selected in Solution Explorer; Visual Studio loads
    // the client itself when a document opens later.
    [Fact, Trait("Category", "Unit")]
    public async Task Without_an_open_Daml_document_nothing_is_asked()
    {
        _documentOpen = false;
        var running = Check().RunAsync(CancellationToken.None);
        _time.Advance(Grace);

        (await running).ShouldBeFalse();
        _asked.ShouldBe(0);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_client_loaded_while_the_documents_were_looked_at_is_left_alone()
    {
        var check = new MissedClientLoad(
            () => _loaded,
            _ =>
            {
                _loaded = true;
                return Task.FromResult(true);
            },
            () =>
            {
                _asked++;
                return Task.CompletedTask;
            },
            NullDamlLogger.Instance,
            _time,
            Grace);
        var running = check.RunAsync(CancellationToken.None);
        _time.Advance(Grace);

        (await running).ShouldBeFalse();
        _asked.ShouldBe(0);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task What_happened_is_logged()
    {
        var logger = new RecordingLogger();
        var check = new MissedClientLoad(() => false, _ => Task.FromResult(true), () => Task.CompletedTask, logger, _time, Grace);
        var running = check.RunAsync(CancellationToken.None);
        _time.Advance(Grace);
        await running;

        logger.Entries.ShouldContain(e => e.Level == DamlLogLevel.Information && e.Message.Contains("didn't load the language client"));
    }
}
