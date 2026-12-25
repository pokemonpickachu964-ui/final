using System;
using System.Collections.Generic;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Hotkeys;

namespace OverlayAssistant.Core.Tests;

public sealed class FakeHotkeyRegistrar : IHotkeyRegistrar
{
    public List<(int Id, HotkeyAction Action, HotkeySpec Spec)> Registrations { get; } = new();

    public List<int> Unregistered { get; } = new();

    public Dictionary<int, int> FailWithNativeError { get; } = new();

    public bool UnregisterSucceeds { get; set; } = true;

    public HotkeyRegistrationResult Register(int id, HotkeyAction action, HotkeySpec spec)
    {
        if (FailWithNativeError.TryGetValue(id, out var code))
        {
            return HotkeyRegistrationResult.Failed(action, spec, "Hotkey is already registered by another application.", code);
        }

        Registrations.Add((id, action, spec));
        return HotkeyRegistrationResult.Ok(action, spec);
    }

    public bool Unregister(int id)
    {
        Unregistered.Add(id);
        return UnregisterSucceeds;
    }
}

public static class HotkeySpecTests
{
    public static void Run()
    {
        Parsing();
        Rejections();
        Win32Flags();
        RoundTrip();
        KeyNames();
        Equality();
    }

    private static void Parsing()
    {
        Check.True(HotkeySpec.TryParse("Ctrl+Alt+O", out var spec, out var error), "Ctrl+Alt+O parses");
        Check.Equal(string.Empty, error, "successful parse has no error text");
        Check.NotNull(spec, "parsed spec is returned");
        Check.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, spec!.Modifiers, "modifiers are parsed");
        Check.Equal("O", spec.KeyName, "key name is canonical");
        Check.Equal(0x4F, spec.VirtualKey, "O maps to VK 0x4F");
        Check.Equal("Ctrl+Alt+O", spec.ToDisplayString(), "display string is canonical");

        Check.True(HotkeySpec.TryParse("shift+f9", out var lower, out _), "lower-case hotkey parses");
        Check.Equal(HotkeyModifiers.Shift, lower!.Modifiers, "lower-case modifier is parsed");
        Check.Equal("F9", lower.KeyName, "function key name is canonical");
        Check.Equal(0x78, lower.VirtualKey, "F9 maps to VK 0x78");
        Check.Equal("Shift+F9", lower.ToDisplayString(), "display string uses canonical capitals");

        Check.True(HotkeySpec.TryParse("Win+Space", out var win, out _), "Win+Space parses");
        Check.Equal(HotkeyModifiers.Win, win!.Modifiers, "Win modifier is parsed");
        Check.Equal(0x20, win.VirtualKey, "Space maps to VK 0x20");

        Check.True(HotkeySpec.TryParse("Alt+Control+Shift+Win+PageUp", out var all, out _), "all four modifiers parse");
        Check.Equal(
            HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Win,
            all!.Modifiers,
            "all four modifiers are combined");
        Check.Equal("Ctrl+Alt+Shift+Win+PageUp", all.ToDisplayString(), "display order is stable regardless of input order");
    }

    private static void Rejections()
    {
        Check.False(HotkeySpec.TryParse(string.Empty, out _, out var emptyError), "empty hotkey is rejected");
        Check.True(emptyError.Contains("empty", StringComparison.OrdinalIgnoreCase), "empty hotkey explains why");

        Check.False(HotkeySpec.TryParse("   ", out _, out _), "blank hotkey is rejected");
        Check.False(HotkeySpec.TryParse("Ctrl+Alt", out _, out var noKeyError), "modifiers without a key are rejected");
        Check.True(noKeyError.Contains("no key", StringComparison.OrdinalIgnoreCase), "missing key is explained");
        Check.False(HotkeySpec.TryParse("O", out _, out var noModError), "a bare key is rejected");
        Check.True(noModError.Contains("modifier", StringComparison.OrdinalIgnoreCase), "missing modifier is explained");
        Check.False(HotkeySpec.TryParse("Ctrl+Ctrl+O", out _, out var duplicateError), "a repeated modifier is rejected");
        Check.True(duplicateError.Contains("repeats", StringComparison.OrdinalIgnoreCase), "repeated modifier is explained");
        Check.False(HotkeySpec.TryParse("Ctrl+O+P", out _, out var twoKeysError), "two keys are rejected");
        Check.True(twoKeysError.Contains("more than one key", StringComparison.OrdinalIgnoreCase), "two keys are explained");
        Check.False(HotkeySpec.TryParse("Ctrl+Foo", out _, out var unknownKeyError), "an unknown key is rejected");
        Check.True(unknownKeyError.Contains("not a supported key", StringComparison.OrdinalIgnoreCase), "unknown key is explained");
        Check.False(HotkeySpec.TryParse("Ctrl+F25", out _, out _), "F25 is out of range");
        Check.False(HotkeySpec.TryParse("Ctrl++O", out _, out _), "an empty token is rejected");
        Check.Throws<FormatException>(() => HotkeySpec.Parse("nonsense"), "Parse throws for invalid input");
    }

    private static void Win32Flags()
    {
        var ctrlAlt = HotkeySpec.Parse("Ctrl+Alt+O");
        Check.Equal(0x4003u, ctrlAlt.Win32Modifiers, "Ctrl+Alt includes MOD_NOREPEAT");

        var shift = HotkeySpec.Parse("Shift+F9");
        Check.Equal(0x4004u, shift.Win32Modifiers, "Shift flag is 0x0004");

        var win = HotkeySpec.Parse("Win+Space");
        Check.Equal(0x4008u, win.Win32Modifiers, "Win flag is 0x0008");

        Check.Equal(0x4000u, HotkeySpec.ToWin32Modifiers(HotkeyModifiers.None), "no modifiers is MOD_NOREPEAT only");
    }

    private static void RoundTrip()
    {
        var parsed = HotkeySpec.Parse("ctrl+alt+o");
        var reparsed = HotkeySpec.Parse(parsed.ToDisplayString());
        Check.True(parsed.Equals(reparsed), "display string round-trips through the parser");
        Check.Equal(parsed.GetHashCode(), reparsed.GetHashCode(), "equal specs share a hash code");
    }

    private static void KeyNames()
    {
        Check.True(HotkeySpec.TryResolveKey("a", out var letterName, out var letterVk), "single letter resolves");
        Check.Equal("A", letterName, "single letter is upper-cased");
        Check.Equal(0x41, letterVk, "A maps to VK 0x41");

        Check.True(HotkeySpec.TryResolveKey("F12", out _, out var f12), "F12 resolves");
        Check.Equal(0x7B, f12, "F12 maps to VK 0x7B");

        Check.True(HotkeySpec.TryResolveKey("PageUp", out var pageUpName, out var pageUpVk), "PageUp resolves");
        Check.Equal("PageUp", pageUpName, "PageUp keeps its canonical name");
        Check.Equal(0x21, pageUpVk, "PageUp maps to VK 0x21");

        Check.True(HotkeySpec.TryResolveKey("5", out _, out var digit), "digit resolves");
        Check.Equal(0x35, digit, "5 maps to VK 0x35");

        Check.False(HotkeySpec.TryResolveKey("F0", out _, out _), "F0 does not resolve");
        Check.False(HotkeySpec.TryResolveKey("", out _, out _), "empty key does not resolve");
        Check.False(HotkeySpec.TryResolveKey("SymbolThatDoesNotExist", out _, out _), "unknown name does not resolve");
    }

    private static void Equality()
    {
        var first = HotkeySpec.Parse("Ctrl+Alt+O");
        var second = HotkeySpec.Parse("Alt+Ctrl+O");
        Check.True(first == second || first.Equals(second), "modifier order does not change identity");
        Check.False(first.Equals(HotkeySpec.Parse("Ctrl+Alt+P")), "different keys are not equal");
        Check.False(first.Equals(null), "a spec never equals null");
    }
}

public static class HotkeyServiceTests
{
    public static void Run()
    {
        Registration();
        Rejections();
        Rebinding();
        Conflicts();
        Duplicates();
        ReleaseAll();
        ArgumentChecks();
    }

    private static (HotkeyService Service, FakeHotkeyRegistrar Registrar, InMemoryLogSink Log) Create()
    {
        var registrar = new FakeHotkeyRegistrar();
        var log = new InMemoryLogSink();
        return (new HotkeyService(registrar, log), registrar, log);
    }

    private static Dictionary<HotkeyAction, string?> Bindings(string? showHide, string? startStop) =>
        new()
        {
            [HotkeyAction.ToggleShowHide] = showHide,
            [HotkeyAction.ToggleStartStop] = startStop,
        };

    private static HotkeyRegistrationResult ResultFor(
        IReadOnlyList<HotkeyRegistrationResult> results,
        HotkeyAction action)
    {
        foreach (var result in results)
        {
            if (result.Action == action)
            {
                return result;
            }
        }

        throw new InvalidOperationException($"No result for {action}.");
    }

    private static int IdFor(FakeHotkeyRegistrar registrar, HotkeyAction action)
    {
        foreach (var registration in registrar.Registrations)
        {
            if (registration.Action == action)
            {
                return registration.Id;
            }
        }

        return -1;
    }

    private static void Registration()
    {
        var (service, registrar, log) = Create();
        var results = service.Apply(Bindings("Ctrl+Alt+O", "Ctrl+Alt+S"));

        Check.Equal(2, results.Count, "two results are returned");
        Check.True(
            ResultFor(results, HotkeyAction.ToggleShowHide).Success &&
            ResultFor(results, HotkeyAction.ToggleStartStop).Success,
            "both registrations succeed");
        Check.Equal(2, registrar.Registrations.Count, "both hotkeys reach the registrar");
        Check.Equal(2, service.ActiveBindings.Count, "both bindings are active");
        Check.Equal(1, IdFor(registrar, HotkeyAction.ToggleShowHide), "show/hide uses id 1");
        Check.Equal(2, IdFor(registrar, HotkeyAction.ToggleStartStop), "start/stop uses id 2");
        Check.True(log.Contains(LogLevel.Info, "Registered hotkey"), "successful registration is logged");
    }

    private static void Rejections()
    {
        var (service, registrar, log) = Create();
        var results = service.Apply(Bindings("Ctrl+", "Ctrl+Alt+S"));

        Check.Equal(2, results.Count, "both actions report a result");
        Check.False(ResultFor(results, HotkeyAction.ToggleShowHide).Success, "the invalid hotkey fails");
        Check.True(ResultFor(results, HotkeyAction.ToggleShowHide).Error!.Length > 0, "the failure carries a message");
        Check.True(ResultFor(results, HotkeyAction.ToggleStartStop).Success, "the valid hotkey still registers");
        Check.Equal(1, registrar.Registrations.Count, "only the valid hotkey is registered");
        Check.Equal(1, service.ActiveBindings.Count, "only the valid binding is active");
        Check.True(log.Contains(LogLevel.Warning, "was rejected"), "the rejection is logged as a warning");

        var emptyResults = service.Apply(Bindings(null, "Ctrl+Alt+S"));
        var emptyResult = ResultFor(emptyResults, HotkeyAction.ToggleShowHide);
        Check.False(emptyResult.Success, "a missing hotkey fails");
        Check.True(emptyResult.Error!.Contains("No hotkey", StringComparison.OrdinalIgnoreCase), "missing hotkey is explained");
    }

    private static void Rebinding()
    {
        var (service, registrar, _) = Create();
        service.Apply(Bindings("Ctrl+Alt+O", "Ctrl+Alt+S"));
        var results = service.Apply(Bindings("Ctrl+Alt+P", "Ctrl+Alt+S"));

        Check.True(ResultFor(results, HotkeyAction.ToggleShowHide).Success, "rebinding succeeds");
        Check.True(registrar.Unregistered.Contains(1), "the previous show/hide hotkey was unregistered first");
        Check.Equal(0x50, service.ActiveBindings[HotkeyAction.ToggleShowHide].VirtualKey, "the new binding is active");
        Check.Equal(0x53, service.ActiveBindings[HotkeyAction.ToggleStartStop].VirtualKey, "the untouched binding stays active");
    }

    private static void Conflicts()
    {
        var (service, registrar, log) = Create();
        registrar.FailWithNativeError[1] = HotkeyNativeErrors.HotkeyAlreadyRegistered;

        var results = service.Apply(Bindings("Ctrl+Alt+O", "Ctrl+Alt+S"));

        var failed = ResultFor(results, HotkeyAction.ToggleShowHide);
        Check.False(failed.Success, "a conflicting hotkey is reported as failed");
        Check.True(failed.IsConflict, "error 1409 is identified as a conflict");
        Check.Equal(1409, failed.NativeErrorCode ?? 0, "the Win32 error code is preserved");
        Check.True(ResultFor(results, HotkeyAction.ToggleStartStop).Success, "the non-conflicting hotkey still registers");
        Check.False(service.ActiveBindings.ContainsKey(HotkeyAction.ToggleShowHide), "the conflicting binding is not marked active");
        Check.True(log.Contains(LogLevel.Warning, "Failed to register"), "the conflict is logged");
    }

    private static void Duplicates()
    {
        var (service, registrar, log) = Create();
        var results = service.Apply(Bindings("Ctrl+Alt+O", "Ctrl+Alt+O"));

        var showHideDuplicate = ResultFor(results, HotkeyAction.ToggleShowHide);
        var startStopDuplicate = ResultFor(results, HotkeyAction.ToggleStartStop);

        // Dictionary iteration order is not contractual: assert exactly one side wins.
        Check.True(
            showHideDuplicate.Success != startStopDuplicate.Success,
            "exactly one of two identical hotkeys registers");
        var duplicate = showHideDuplicate.Success ? startStopDuplicate : showHideDuplicate;
        Check.False(duplicate.Success, "the second use of the same hotkey is rejected");
        Check.True(duplicate.Error!.Contains("already assigned", StringComparison.OrdinalIgnoreCase), "duplicate use is explained");
        Check.Equal(1, registrar.Registrations.Count, "only one registration reaches the OS");
        Check.True(log.Contains(LogLevel.Warning, "already assigned"), "duplicate use is logged");
    }

    private static void ReleaseAll()
    {
        var (service, registrar, _) = Create();
        service.Apply(Bindings("Ctrl+Alt+O", "Ctrl+Alt+S"));
        service.ReleaseAll();

        Check.Equal(0, service.ActiveBindings.Count, "releasing clears the active bindings");
        Check.True(registrar.Unregistered.Contains(1) && registrar.Unregistered.Contains(2), "both ids are unregistered");

        registrar.UnregisterSucceeds = false;
        service.Apply(Bindings("Ctrl+Alt+O", "Ctrl+Alt+S"));
        Check.DoesNotThrow(service.ReleaseAll, "a failing unregister does not throw");
    }

    private static void ArgumentChecks()
    {
        var (service, _, _) = Create();
        Check.Throws<ArgumentNullException>(() => service.Apply(null!), "null bindings are rejected");
    }
}
