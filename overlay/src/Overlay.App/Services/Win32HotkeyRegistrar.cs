using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using OverlayAssistant.App.Interop;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Hotkeys;

namespace OverlayAssistant.App.Services;

/// <summary>
/// Registers global hotkeys with RegisterHotKey against a control-panel window and raises
/// <see cref="Pressed"/> when Windows delivers WM_HOTKEY. Every failure is turned into a
/// <see cref="HotkeyRegistrationResult"/> carrying the Win32 error code, so the UI can say
/// exactly why a shortcut did not take effect.
/// </summary>
public sealed class Win32HotkeyRegistrar : IHotkeyRegistrar, IDisposable
{
    private readonly HwndSource _source;
    private readonly ILogSink _log;
    private readonly Dictionary<int, HotkeyAction> _registered = new();
    private readonly HwndSourceHook _hook;
    private bool _disposed;

    public Win32HotkeyRegistrar(HwndSource source, ILogSink log)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _hook = WndProc;
        _source.AddHook(_hook);
    }

    public event Action<HotkeyAction>? Pressed;

    public HotkeyRegistrationResult Register(int id, HotkeyAction action, HotkeySpec spec)
    {
        if (spec is null)
        {
            throw new ArgumentNullException(nameof(spec));
        }

        if (_source.Handle == IntPtr.Zero)
        {
            return HotkeyRegistrationResult.Failed(action, spec, "The control panel window is not ready.");
        }

        // Re-registering the same id must not leak the previous registration.
        NativeMethods.UnregisterHotKey(_source.Handle, id);

        if (!NativeMethods.RegisterHotKey(_source.Handle, id, spec.Win32Modifiers, (uint)spec.VirtualKey))
        {
            var code = Marshal.GetLastWin32Error();
            var message = code == HotkeyNativeErrors.HotkeyAlreadyRegistered
                ? "This hotkey is already registered by another application."
                : new Win32Exception(code).Message;

            _log.Warn(
                $"RegisterHotKey failed for {spec.ToDisplayString()}.",
                $"Win32 error {code}: {message}");

            return HotkeyRegistrationResult.Failed(action, spec, message, code);
        }

        _registered[id] = action;
        return HotkeyRegistrationResult.Ok(action, spec);
    }

    public bool Unregister(int id)
    {
        if (_source.Handle == IntPtr.Zero)
        {
            _registered.Remove(id);
            return false;
        }

        var released = NativeMethods.UnregisterHotKey(_source.Handle, id);
        _registered.Remove(id);
        return released;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var id in new List<int>(_registered.Keys))
        {
            Unregister(id);
        }

        try
        {
            _source.RemoveHook(_hook);
        }
        catch (InvalidOperationException)
        {
            // The window may already be gone during shutdown.
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != NativeMethods.WmHotkey)
        {
            return IntPtr.Zero;
        }

        var id = wParam.ToInt32();
        if (_registered.TryGetValue(id, out var action))
        {
            _log.Info($"Hotkey pressed: {action}.");
            handled = true;
            Pressed?.Invoke(action);
        }

        return IntPtr.Zero;
    }
}
