using System.Windows.Input;
using Microsoft.Win32;
using MicaDesk.Helpers;

namespace MicaDesk.Services;

public sealed class HotkeyAndStartupService : IDisposable
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRegistryName = "MicaDesk";
    private const int ToggleHotkeyId = 0x51D3;

    private IntPtr _registeredHwnd;
    private bool _isHotkeyRegistered;
    private uint _registeredModifiers;
    private uint _registeredVk;

    public bool IsHotkeyRegistered => _isHotkeyRegistered;

    public bool RegisterToggleHotkey(IntPtr hwnd, string hotkeyText)
    {
        if (hwnd == IntPtr.Zero || !TryParseHotkey(hotkeyText, out uint modifiers, out uint vk))
        {
            return false;
        }

        var prevHwnd = _registeredHwnd;
        bool hadPrev = _isHotkeyRegistered;
        uint prevMods = _registeredModifiers;
        uint prevVk = _registeredVk;

        UnregisterToggleHotkey();

        bool ok = Win32WindowHelper.RegisterHotKey(
            hwnd,
            ToggleHotkeyId,
            modifiers | Win32WindowHelper.MOD_NOREPEAT,
            vk);

        if (ok)
        {
            _registeredHwnd = hwnd;
            _registeredModifiers = modifiers;
            _registeredVk = vk;
            _isHotkeyRegistered = true;
            return true;
        }

        // Restore previous binding on failure so user is not left without a hotkey
        if (hadPrev && prevHwnd != IntPtr.Zero)
        {
            if (Win32WindowHelper.RegisterHotKey(
                prevHwnd,
                ToggleHotkeyId,
                prevMods | Win32WindowHelper.MOD_NOREPEAT,
                prevVk))
            {
                _registeredHwnd = prevHwnd;
                _registeredModifiers = prevMods;
                _registeredVk = prevVk;
                _isHotkeyRegistered = true;
            }
        }

        return false;
    }

    public void UnregisterToggleHotkey()
    {
        if (_isHotkeyRegistered && _registeredHwnd != IntPtr.Zero)
        {
            Win32WindowHelper.UnregisterHotKey(_registeredHwnd, ToggleHotkeyId);
            _isHotkeyRegistered = false;
        }
    }

    public static bool IsToggleHotkeyMessage(IntPtr wParam) => wParam.ToInt64() == ToggleHotkeyId;

    public bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            var value = key?.GetValue(AppRegistryName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public void RefreshStartupPathIfEnabled()
    {
        if (IsStartupEnabled())
        {
            SetStartupEnabled(true);
        }
    }

    public bool SetStartupEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath);

            if (key == null)
            {
                return false;
            }

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) ||
                    string.Equals(System.IO.Path.GetFileNameWithoutExtension(exePath), "dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    // Running via 'dotnet run'/host: don't register the dotnet host as the startup item
                    return false;
                }

                key.SetValue(AppRegistryName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(AppRegistryName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseHotkey(string hotkeyText, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;

        if (string.IsNullOrWhiteSpace(hotkeyText))
        {
            return false;
        }

        var parts = hotkeyText.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "ALT":
                    modifiers |= Win32WindowHelper.MOD_ALT;
                    break;
                case "CTRL":
                case "CONTROL":
                    modifiers |= Win32WindowHelper.MOD_CONTROL;
                    break;
                case "SHIFT":
                    modifiers |= Win32WindowHelper.MOD_SHIFT;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= Win32WindowHelper.MOD_WIN;
                    break;
                default:
                    if (vk != 0)
                    {
                        return false;
                    }
                    if (part.Length == 1 && char.IsDigit(part[0]))
                    {
                        vk = (uint)KeyInterop.VirtualKeyFromKey(Key.D0 + (part[0] - '0'));
                        break;
                    }
                    if (!part.All(char.IsDigit) && Enum.TryParse<Key>(part, ignoreCase: true, out var key))
                    {
                        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                        if (vk == 0) return false;
                    }
                    else
                    {
                        return false;
                    }
                    break;
            }
        }

        return modifiers != 0 && vk != 0;
    }

    public void Dispose()
    {
        UnregisterToggleHotkey();
    }
}
