using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tests;

/// <summary>Capture service stub: returns a canned outcome and records calls.</summary>
internal sealed class FakeScreenCapture : IScreenCaptureService
{
    private readonly Func<ScreenCaptureRequest, string, ScreenCaptureOutcome> _handler;

    internal FakeScreenCapture(Func<ScreenCaptureRequest, string, ScreenCaptureOutcome> handler)
    {
        _handler = handler;
    }

    internal int CaptureCalls { get; private set; }

    internal IReadOnlyList<PhysicalRect> Monitors { get; set; } =
        new[] { new PhysicalRect(0, 0, 1920, 1080) };

    public IReadOnlyList<PhysicalRect> GetMonitors() => Monitors;

    public Task<ScreenCaptureOutcome> CaptureAsync(
        ScreenCaptureRequest request,
        string outputPngPath,
        CancellationToken cancellationToken)
    {
        CaptureCalls++;
        return Task.FromResult(_handler(request, outputPngPath));
    }
}

/// <summary>Detector stub: returns a canned result and records calls.</summary>
internal sealed class FakeDetectorClient : ITableDetectorClient
{
    private readonly Func<string, TableDetectionResult> _handler;

    internal FakeDetectorClient(Func<string, TableDetectionResult> handler)
    {
        _handler = handler;
    }

    internal int DetectCalls { get; private set; }

    internal string? LastFramePath { get; private set; }

    public Task<TableDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken)
    {
        DetectCalls++;
        LastFramePath = framePath;
        return Task.FromResult(_handler(framePath));
    }
}

/// <summary>Runner stub used by the detector-client tests; it writes the JSON the CLI would.</summary>
internal sealed class StubDetectorRunner : ITableDetectorRunner
{
    private readonly Func<IReadOnlyList<string>, TableDetectorProcessResult> _handler;

    internal StubDetectorRunner(Func<IReadOnlyList<string>, TableDetectorProcessResult> handler)
    {
        _handler = handler;
    }

    internal int Calls { get; private set; }

    internal IReadOnlyList<string> LastArguments { get; private set; } = Array.Empty<string>();

    internal string LastExecutable { get; private set; } = string.Empty;

    public Task<TableDetectorProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        Calls++;
        LastExecutable = executable;
        LastArguments = arguments;
        return Task.FromResult(_handler(arguments));
    }

    /// <summary>Writes a payload to the path passed as <c>--json</c>.</summary>
    internal static void WritePayload(IReadOnlyList<string> arguments, string payload)
    {
        var path = FindArgument(arguments, "--json");
        if (path is null)
        {
            throw new InvalidOperationException("The client did not pass --json.");
        }

        System.IO.File.WriteAllText(path, payload);
    }

    internal static string? FindArgument(IReadOnlyList<string> arguments, string name)
    {
        for (var index = 0; index < arguments.Count - 1; index++)
        {
            if (string.Equals(arguments[index], name, StringComparison.Ordinal))
            {
                return arguments[index + 1];
            }
        }

        return null;
    }
}
