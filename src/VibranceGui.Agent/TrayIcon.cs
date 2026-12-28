using System.Runtime.InteropServices;

namespace VibranceGui.Agent;

/// <param name="Text">Null for a separator.</param>
internal readonly record struct MenuEntry(uint Id, string? Text, bool Enabled = true, bool Checked = false, bool Default = false);

/// <summary>The icon next to the clock and its menu.</summary>
internal sealed unsafe class TrayIcon : IDisposable
{
    public const uint CallbackMessage = 0x8000 + 1;

    private readonly nint _window;
    private readonly nint _icon;

    public TrayIcon(nint window)
    {
        Keeper = new IconKeeper(Call);
        _window = window;
        // 32512 is the number the compiler gives to the icon of the program.
        nint module = Native.GetModuleHandleW(0);
        int size = Native.GetSystemMetrics(Native.SmallIconWidth);
        _icon = Native.LoadImageW(module, 32512, Native.ImageIcon, size, size, 0);
        if (_icon == 0) _icon = Native.LoadImageW(0, 32512, Native.ImageIcon, 0, 0, Native.Shared);
    }

    /// <summary>What to show, and when to try again.</summary>
    public IconKeeper Keeper { get; }

    private bool Call(IconCall call, string text)
    {
        var data = NewData();
        data.Version = 4;
        data.Flags = Native.NifMessage | Native.NifIcon | Native.NifTip | Native.NifShowTip;
        data.CallbackMessage = CallbackMessage;
        data.Icon = _icon;
        string tip = "vibranceGUI\n" + text;
        tip.AsSpan(0, Math.Min(tip.Length, 127)).CopyTo(new Span<char>(data.Tip, 128));
        uint message = call switch { IconCall.Add => Native.NimAdd, IconCall.Modify => Native.NimModify, _ => Native.NimSetVersion };
        return Native.Shell_NotifyIconW(message, &data) != 0;
    }

    /// <summary>Shows a menu and waits for the choice.</summary>
    /// <returns>The id of the chosen entry, or 0.</returns>
    public uint ChooseFromMenu(int x, int y, ReadOnlySpan<MenuEntry> entries)
    {
        nint menu = Native.CreatePopupMenu();
        if (menu == 0) return 0;
        try
        {
            foreach (var entry in entries)
            {
                uint flags = entry.Text is null ? Native.MfSeparator
                    : (entry.Enabled ? 0 : Native.MfGrayed) | (entry.Checked ? Native.MfChecked : 0);
                Native.AppendMenuW(menu, flags, entry.Id, entry.Text?.Replace("&", "&&"));
                if (entry.Default) Native.SetMenuDefaultItem(menu, entry.Id, 0);
            }
            // Without this the menu would stay open when the user clicks somewhere else.
            Native.SetForegroundWindow(_window);
            uint chosen = Native.TrackPopupMenuEx(menu, Native.TpmReturnCommand | Native.TpmRightButton | Native.TpmBottomAlign, x, y, _window, 0);
            Native.PostMessageW(_window, 0, 0, 0);
            return chosen;
        }
        finally
        {
            Native.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        var data = NewData();
        Native.Shell_NotifyIconW(Native.NimDelete, &data);
    }

    private Native.NotifyIconData NewData()
    {
        Native.NotifyIconData data = default;
        data.Size = (uint)sizeof(Native.NotifyIconData);
        data.Window = _window;
        data.Id = 1;
        return data;
    }
}
