using System.Windows.Input;
using System.Windows.Interop;

namespace Telemetra.Core;

/// <summary>
/// Hotkey globali tramite RegisterHotKey su una finestra message-only dedicata.
/// Nessun hook di tastiera (anti-cheat safe): è un'API Win32 standard.
/// Le callback vengono eseguite sul thread UI.
/// </summary>
public sealed class GlobalHotkeys : IDisposable
{
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _actions = new();
    private int _nextId = 0xB000;

    public GlobalHotkeys()
    {
        var p = new HwndSourceParameters("TelemetraHUD.Hotkeys")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE: finestra invisibile solo-messaggi
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    /// <summary>
    /// Registra una combinazione tipo "Ctrl+Shift+F10". False se non valida o già in uso da un'altra app.
    /// Con <paramref name="repeat"/> l'azione si ripete finché il tasto resta premuto (es. opacità graduale).
    /// </summary>
    public bool Register(string gesture, Action action, bool repeat = false)
    {
        if (!TryParse(gesture, out uint mods, out uint vk)) return false;
        int id = _nextId++;
        if (!Win32.RegisterHotKey(_source.Handle, id, mods | (repeat ? 0 : Win32.MOD_NOREPEAT), vk)) return false;
        _actions[id] = action;
        return true;
    }

    public void UnregisterAll()
    {
        foreach (int id in _actions.Keys) Win32.UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var action))
        {
            handled = true;
            action();
        }
        return IntPtr.Zero;
    }

    public static bool TryParse(string? gesture, out uint mods, out uint vk)
    {
        mods = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(gesture)) return false;

        Key key = Key.None;
        foreach (var token in gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (token.ToLowerInvariant())
            {
                case "ctrl":
                case "control": mods |= Win32.MOD_CONTROL; break;
                case "alt": mods |= Win32.MOD_ALT; break;
                case "shift": mods |= Win32.MOD_SHIFT; break;
                case "win": mods |= Win32.MOD_WIN; break;
                default:
                    // Enum.TryParse accetta anche numeri ("1" = Key.Cancel): per le cifre usiamo KeyConverter.
                    if (int.TryParse(token, out _) || !Enum.TryParse(token, ignoreCase: true, out key))
                    {
                        try { key = (Key)new KeyConverter().ConvertFromInvariantString(token)!; }
                        catch { return false; }
                    }
                    break;
            }
        }

        if (key == Key.None) return false;
        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return vk != 0;
    }

    public static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
