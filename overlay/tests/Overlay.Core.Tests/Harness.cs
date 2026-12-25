using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OverlayAssistant.Core.Tests;

/// <summary>Minimal assertion helpers - keeps the test project free of package dependencies.</summary>
public static class Check
{
    private static readonly List<string> FailureMessages = new();

    public static string CurrentSuite { get; set; } = "(none)";

    public static int Passed { get; private set; }

    public static int Failed { get; private set; }

    public static IReadOnlyList<string> Failures => FailureMessages;

    public static void True(bool condition, string name)
    {
        if (condition)
        {
            Passed++;
            return;
        }

        Failed++;
        FailureMessages.Add($"[{CurrentSuite}] {name}");
    }

    public static void False(bool condition, string name) => True(!condition, name);

    public static void Null(object? value, string name) => True(value is null, name);

    public static void NotNull(object? value, string name) => True(value is not null, name);

    public static void Equal<T>(T expected, T actual, string name)
    {
        var passed = EqualityComparer<T>.Default.Equals(expected, actual);
        True(passed, passed ? name : $"{name} (expected {Format(expected)}, got {Format(actual)})");
    }

    public static void NotEqual<T>(T unexpected, T actual, string name)
    {
        var passed = !EqualityComparer<T>.Default.Equals(unexpected, actual);
        True(passed, passed ? name : $"{name} (did not expect {Format(unexpected)})");
    }

    public static void Close(double expected, double actual, double tolerance, string name)
    {
        var passed = !double.IsNaN(actual) && Math.Abs(expected - actual) <= tolerance;
        True(
            passed,
            passed
                ? name
                : $"{name} (expected {Format(expected)} +/- {Format(tolerance)}, got {Format(actual)})");
    }

    public static void Throws<TException>(Action action, string name)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            Passed++;
            return;
        }
        catch (Exception ex)
        {
            Failed++;
            FailureMessages.Add($"[{CurrentSuite}] {name} (threw {ex.GetType().Name} instead)");
            return;
        }

        Failed++;
        FailureMessages.Add($"[{CurrentSuite}] {name} (no exception thrown)");
    }

    public static void DoesNotThrow(Action action, string name)
    {
        try
        {
            action();
            Passed++;
        }
        catch (Exception ex)
        {
            Failed++;
            FailureMessages.Add($"[{CurrentSuite}] {name} (threw {ex.GetType().Name}: {ex.Message})");
        }
    }

    private static string Format<T>(T value) => value switch
    {
        null => "null",
        double d => d.ToString("0.####", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "null",
    };
}

public static class Program
{
    public static int Main()
    {
        var suites = new (string Name, Action Run)[]
        {
            ("CoordinateMapper", CoordinateMapperTests.Run),
            ("OverlaySettings", SettingsTests.Run),
            ("OverlaySettingsStore", SettingsStoreTests.Run),
            ("HotkeySpec", HotkeySpecTests.Run),
            ("HotkeyService", HotkeyServiceTests.Run),
            ("CalibrationGeometry", CalibrationGeometryTests.Run),
            ("TableDetectionParsing", TableDetectionParsingTests.Run),
            ("TableDetectorClient", TableDetectorClientTests.Run),
            ("CaptureRegionResolver", CaptureRegionResolverTests.Run),
            ("TableDetectionCoordinator", TableDetectionCoordinatorTests.Run),
            ("DetectionOverlayGeometry", DetectionOverlayGeometryTests.Run),
            ("BallDetectionParsing", BallDetectionParsingTests.Run),
            ("BallDetectorClient", BallDetectorClientTests.Run),
            ("BallTrackerClient", BallTrackerClientTests.Run),
            ("BallTrackingCoordinator", BallTrackingCoordinatorTests.Run),
            ("TrackingOverlayGeometry", TrackingOverlayGeometryTests.Run),
            ("CueDetectionParsing", CueParsingTests.Run),
            ("CueDetectorClient", CueDetectorClientTests.Run),
            ("CueDetectionCoordinator", CueDetectionCoordinatorTests.Run),
            ("CueOverlayGeometry", CueOverlayGeometryTests.Run),
            ("ShotEventParsing", ShotEventParsingTests.Run),
            ("ShotEventClient", ShotEventClientTests.Run),
            ("SessionLog", SessionLogTests.Run),
            ("BallPositionSelection", BallPositionTests.Run),
        };

        foreach (var suite in suites)
        {
            Check.CurrentSuite = suite.Name;
            var before = Check.Passed + Check.Failed;
            suite.Run();
            var count = Check.Passed + Check.Failed - before;
            Console.WriteLine($"{suite.Name,-22} {count,3} checks");
        }

        Console.WriteLine();
        Console.WriteLine($"checks run : {Check.Passed + Check.Failed}");
        Console.WriteLine($"passed     : {Check.Passed}");
        Console.WriteLine($"failed     : {Check.Failed}");

        if (Check.Failures.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("failures:");
            foreach (var failure in Check.Failures)
            {
                Console.WriteLine("  - " + failure);
            }
        }

        Console.WriteLine();
        Console.WriteLine(Check.Failed == 0 ? "RESULT: PASS" : "RESULT: FAIL");
        return Check.Failed == 0 ? 0 : 1;
    }
}
