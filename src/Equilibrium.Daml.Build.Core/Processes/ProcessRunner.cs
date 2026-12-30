using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Equilibrium.Daml.Build.Core.Processes;

/// <summary>
/// <see cref="IProcessRunner"/> that creates every process inside its own kill-on-close Job
/// Object, so nothing it starts can outlive it or the host.
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    // What a program wrote is in the pipe's buffer by the time it has exited, so reading the rest
    // takes no time; this only has to cover a busy machine.
    private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TreeCheck = TimeSpan.FromMilliseconds(100);

    private readonly Action<StartStage, int>? _startHook;
    private readonly Action<string>? _report;

    /// <summary>Creates a runner.</summary>
    public ProcessRunner()
    {
    }

    /// <summary>Creates a runner that tells what went wrong with a program as soon as it does.</summary>
    /// <param name="report">
    /// Gets a sentence for a log when a program was stopped for taking too long, and when its output
    /// was still held open after it had ended. Called on any thread.
    /// </param>
    public ProcessRunner(Action<string> report) => _report = report ?? throw new ArgumentNullException(nameof(report));

    // Lets tests fail a start at a given point to prove nothing is left behind.
    internal ProcessRunner(Action<StartStage, int>? startHook, Action<string>? report = null)
    {
        _startHook = startHook;
        _report = report;
    }

    internal enum StartStage
    {
        JobCreated,
        HandlesInheritable,
        Created,
    }

    /// <inheritdoc />
    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancellationToken)
    {
        if (spec is null)
        {
            throw new ArgumentNullException(nameof(spec));
        }
        cancellationToken.ThrowIfCancellationRequested();

        using var process = JobProcess.Start(spec, _startHook);
        process.StandardInput.Dispose();
        var stdout = new PipeOutput(process.StandardOutput);
        var stderr = new PipeOutput(process.StandardError);
        var read = Task.WhenAll(stdout.Ended, stderr.Ended);

        var limit = spec.Timeout;
        using var timeout = limit is { } span ? new CancellationTokenSource(span) : new CancellationTokenSource();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var stopped = Task.Delay(Timeout.Infinite, stop.Token);
        var finished = Task.WhenAll(process.Exited, EndOfOutputAsync(spec, process, read, stop.Token));
        // Nobody waits for these any more once the program is stopped or its output given up.
        Observe(read);
        Observe(finished);
        if (await Task.WhenAny(finished, stopped).ConfigureAwait(false) != finished)
        {
            process.KillTree();
            // The reads normally end once the pipes close behind the dead tree.
            await Task.WhenAny(read, Task.Delay(DrainLimit, CancellationToken.None)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var end = $"didn't finish within {limit?.TotalSeconds:0.#} s and was stopped.";
            _report?.Invoke($"{Describe(spec)} {end}");
            throw new TimeoutException($"{spec.FileName} {end}");
        }

        await finished.ConfigureAwait(false); // a failed read
        return new ProcessResult(await process.Exited.ConfigureAwait(false), stdout.Text, stderr.Text);
    }

    /// <inheritdoc />
    public IRunningProcess Start(ProcessSpec spec) =>
        JobProcess.Start(spec ?? throw new ArgumentNullException(nameof(spec)), _startHook);

    private static string Describe(ProcessSpec spec) => string.Join(" ", spec.Arguments.Prepend(spec.FileName));

    // A pipe ends when its last writer is gone. That needn't be ours: a process that something else
    // in the host started while ours was being created may have inherited the pipe, and holds it for
    // as long as it runs. So once our own processes are gone, their output counts as complete.
    // The tasks are the run's own and need no particular thread, so awaiting them can't deadlock.
#pragma warning disable VSTHRD003
    private async Task EndOfOutputAsync(ProcessSpec spec, JobProcess process, Task read, CancellationToken stopped)
    {
        await Task.WhenAny(read, process.Exited).ConfigureAwait(false);
        while (!read.IsCompleted && !stopped.IsCancellationRequested && process.IsTreeRunning)
        {
            await Task.WhenAny(read, Task.Delay(TreeCheck, CancellationToken.None)).ConfigureAwait(false);
        }
        if (await Task.WhenAny(read, Task.Delay(DrainLimit, CancellationToken.None)).ConfigureAwait(false) == read)
        {
            await read.ConfigureAwait(false);
            return;
        }
        if (stopped.IsCancellationRequested)
        {
            return; // the caller deals with it
        }
        _report?.Invoke($"{Describe(spec)} has ended, but another process still holds its output open; not waiting for that one.");
    }
#pragma warning restore VSTHRD003

    private static void Observe(Task task) =>
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    // Collects what comes through a pipe, so that it's there even if the pipe never ends.
    private sealed class PipeOutput
    {
        private readonly List<byte> _bytes = new();

        public PipeOutput(Stream pipe) => Ended = ReadAsync(pipe);

        public Task Ended { get; }

        public string Text
        {
            get
            {
                byte[] bytes;
                lock (_bytes)
                {
                    bytes = _bytes.ToArray();
                }
                using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                return reader.ReadToEnd();
            }
        }

        private async Task ReadAsync(Stream pipe)
        {
            var buffer = new byte[16 * 1024];
            int count;
            while ((count = await pipe.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                lock (_bytes)
                {
                    _bytes.AddRange(new ArraySegment<byte>(buffer, 0, count));
                }
            }
        }
    }
}
