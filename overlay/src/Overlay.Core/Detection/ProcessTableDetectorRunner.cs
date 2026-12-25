using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OverlayAssistant.Core.Detection;

/// <summary>
/// Starts the detector as a child process and captures its output.
/// </summary>
/// <remarks>
/// Windows behaviour that this sandbox could not exercise: process creation, killing a
/// hung child and console-output encoding are only verified by reading the code here.
/// A missing interpreter surfaces as <see cref="TableDetectorProcessResult.StartError"/>
/// (Win32Exception), never as an unhandled exception.
/// </remarks>
public sealed class ProcessTableDetectorRunner : ITableDetectorRunner
{
    public async Task<TableDetectorProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(executable))
        {
            return TableDetectorProcessResult.NotStarted("No executable was configured.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return TableDetectorProcessResult.NotStarted("The process could not be started.");
            }
        }
        catch (Win32Exception ex)
        {
            return TableDetectorProcessResult.NotStarted(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return TableDetectorProcessResult.NotStarted(ex.Message);
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        var exit = process.WaitForExitAsync(CancellationToken.None);
        var delay = Task.Delay(timeout, timeoutSource.Token);

        var finished = await Task.WhenAny(exit, delay).ConfigureAwait(false);

        if (finished != exit)
        {
            timeoutSource.Cancel();

            if (cancellationToken.IsCancellationRequested)
            {
                TryKill(process);
                return TableDetectorProcessResult.CreateTimedOut(
                    await SafeResult(stdout).ConfigureAwait(false),
                    await SafeResult(stderr).ConfigureAwait(false));
            }

            TryKill(process);
            return TableDetectorProcessResult.CreateTimedOut(
                await SafeResult(stdout).ConfigureAwait(false),
                await SafeResult(stderr).ConfigureAwait(false));
        }

        var exitCode = process.ExitCode;
        return TableDetectorProcessResult.Completed(
            exitCode,
            await SafeResult(stdout).ConfigureAwait(false),
            await SafeResult(stderr).ConfigureAwait(false));
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        catch (Win32Exception)
        {
            // Cannot kill; the timeout result still stands.
        }
    }

    private static async Task<string> SafeResult(Task<string> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }
}
