using System;
using System.Collections.Generic;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Hotkeys;

public sealed class HotkeyRegistrationResult
{
    private HotkeyRegistrationResult(
        HotkeyAction action,
        HotkeySpec? spec,
        bool success,
        string? error,
        int? nativeErrorCode)
    {
        Action = action;
        Spec = spec;
        Success = success;
        Error = error;
        NativeErrorCode = nativeErrorCode;
    }

    public HotkeyAction Action { get; }

    public HotkeySpec? Spec { get; }

    public bool Success { get; }

    /// <summary>Human readable failure text, suitable for the control panel.</summary>
    public string? Error { get; }

    /// <summary>Win32 error code when the failure came from RegisterHotKey.</summary>
    public int? NativeErrorCode { get; }

    public bool IsConflict => NativeErrorCode == HotkeyNativeErrors.HotkeyAlreadyRegistered;

    public static HotkeyRegistrationResult Ok(HotkeyAction action, HotkeySpec spec) =>
        new(action, spec, true, null, null);

    public static HotkeyRegistrationResult Failed(
        HotkeyAction action,
        HotkeySpec? spec,
        string error,
        int? nativeErrorCode = null) => new(action, spec, false, error, nativeErrorCode);

    public override string ToString() =>
        Success
            ? $"{Action}: {Spec} registered"
            : $"{Action}: {Spec?.ToString() ?? "(none)"} failed - {Error}";
}

public static class HotkeyNativeErrors
{
    /// <summary>ERROR_HOTKEY_ALREADY_REGISTERED.</summary>
    public const int HotkeyAlreadyRegistered = 1409;
}

/// <summary>
/// The OS-facing half of hotkey handling. Implemented by the WPF app with RegisterHotKey and
/// replaced by a fake in the tests, so registration order and failure handling are testable.
/// </summary>
public interface IHotkeyRegistrar
{
    HotkeyRegistrationResult Register(int id, HotkeyAction action, HotkeySpec spec);

    bool Unregister(int id);
}

/// <summary>
/// Owns the mapping from actions to hotkeys: validates the configured strings, unregisters
/// what it previously registered, then registers the new bindings and reports every failure
/// instead of assuming success.
/// </summary>
public sealed class HotkeyService
{
    private readonly IHotkeyRegistrar _registrar;
    private readonly ILogSink _log;
    private readonly Dictionary<HotkeyAction, HotkeySpec> _active = new();
    private readonly Dictionary<HotkeyAction, int> _ids = new();

    public HotkeyService(IHotkeyRegistrar registrar, ILogSink log)
    {
        _registrar = registrar ?? throw new ArgumentNullException(nameof(registrar));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _ids[HotkeyAction.ToggleShowHide] = 1;
        _ids[HotkeyAction.ToggleStartStop] = 2;
    }

    public IReadOnlyDictionary<HotkeyAction, HotkeySpec> ActiveBindings => _active;

    /// <summary>
    /// Applies a set of bindings. Bindings that fail to parse keep the previously active
    /// hotkey for that action, so a typo cannot silently disable a working shortcut.
    /// </summary>
    public IReadOnlyList<HotkeyRegistrationResult> Apply(
        IReadOnlyDictionary<HotkeyAction, string?> bindings)
    {
        if (bindings is null)
        {
            throw new ArgumentNullException(nameof(bindings));
        }

        var results = new List<HotkeyRegistrationResult>();
        var parsed = new Dictionary<HotkeyAction, HotkeySpec>();

        foreach (var pair in bindings)
        {
            if (string.IsNullOrWhiteSpace(pair.Value))
            {
                results.Add(HotkeyRegistrationResult.Failed(
                    pair.Key,
                    null,
                    "No hotkey configured."));
                continue;
            }

            if (!HotkeySpec.TryParse(pair.Value, out var spec, out var error))
            {
                _log.Warn($"Hotkey for {pair.Key} was rejected: {error}");
                results.Add(HotkeyRegistrationResult.Failed(pair.Key, null, error));
                continue;
            }

            if (parsed.ContainsValue(spec!))
            {
                const string duplicate = "This hotkey is already assigned to another action.";
                _log.Warn($"Hotkey {spec} for {pair.Key} was rejected: {duplicate}");
                results.Add(HotkeyRegistrationResult.Failed(pair.Key, spec, duplicate));
                continue;
            }

            parsed[pair.Key] = spec!;
        }

        ReleaseAll(parsed.Keys);

        foreach (var pair in parsed)
        {
            if (_ids.TryGetValue(pair.Key, out var id))
            {
                var result = _registrar.Register(id, pair.Key, pair.Value);
                if (result.Success)
                {
                    _active[pair.Key] = pair.Value;
                    _log.Info($"Registered hotkey {pair.Value.ToDisplayString()} for {pair.Key}.");
                }
                else
                {
                    _log.Warn(
                        $"Failed to register {pair.Value.ToDisplayString()} for {pair.Key}: {result.Error}",
                        result.NativeErrorCode is null
                            ? null
                            : $"Win32 error {result.NativeErrorCode}");
                }

                results.Add(result);
            }
        }

        return results;
    }

    public void ReleaseAll()
    {
        foreach (var pair in _ids)
        {
            if (_active.ContainsKey(pair.Key))
            {
                _registrar.Unregister(pair.Value);
            }
        }

        _active.Clear();
    }

    private void ReleaseAll(ICollection<HotkeyAction> actionsToRebind)
    {
        foreach (var action in actionsToRebind)
        {
            if (_ids.TryGetValue(action, out var id) && _active.ContainsKey(action))
            {
                if (!_registrar.Unregister(id))
                {
                    _log.Warn($"Unregistering the previous hotkey for {action} reported failure.");
                }

                _active.Remove(action);
            }
        }
    }
}
