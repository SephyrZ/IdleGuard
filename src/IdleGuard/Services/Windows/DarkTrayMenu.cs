using System.ComponentModel;
using System.Runtime.InteropServices;
using IdleGuard.Native;
using Microsoft.Win32;

namespace IdleGuard.Services.Windows;

internal sealed class DarkTrayMenu : IDisposable
{
    internal const uint SeparatorId = 5;
    private const uint MenuItem = 1, MeasureItem = 0x2C, DrawItem = 0x2B;
    private const uint Selected = 1, Disabled = 6, Checked = 8;
    private const uint SingleLine = 0x20, NoPrefix = 0x800, VerticallyCentered = 4;
    private readonly nint _window, _font, _background, _selection, _separator;
    private readonly string[] _labels;
    private readonly uint _dpi;

    internal static DarkTrayMenu? CreateIfNeeded(nint window, string[] labels)
    {
        // The tray belongs to the shell, so use the Windows mode when app and shell modes differ.
        const string personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        var contrast = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        if (SystemParametersInfo(0x42, contrast.Size, ref contrast, 0) && (contrast.Flags & 1) != 0) return null;
        return Registry.GetValue(personalize, "SystemUsesLightTheme", 1) is 0 ? new(window, labels) : null;
    }

    private DarkTrayMenu(nint window, string[] labels)
    {
        _window = window;
        _labels = labels;
        _dpi = Math.Max(NativeMethods.GetDpiForWindow(window), 96);
        _background = CreateSolidBrush(0x202020);
        _selection = CreateSolidBrush(0x383838);
        _separator = CreateSolidBrush(0x505050);
        _font = CreateFont(-Scale(14), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 0, 0, "Segoe UI");
        if (_background != 0 && _selection != 0 && _separator != 0 && _font != 0) return;
        Dispose();
        throw new Win32Exception();
    }

    private int Scale(int value) => (value * (int)_dpi + 48) / 96;

    internal void SetOwnerDraw(nint menu, uint id)
    {
        var item = new MenuItemInfo { Size = (uint)Marshal.SizeOf<MenuItemInfo>(), Mask = 0x100, Type = 0x100 };
        if (!SetMenuItemInfo(menu, id, false, in item)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal void SetBackground(nint menu)
    {
        var info = new MenuInfo { Size = (uint)Marshal.SizeOf<MenuInfo>(), Mask = 2, Background = _background };
        if (!SetMenuInfo(menu, in info)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal unsafe bool HandleMessage(uint message, nint data)
    {
        if (data == 0) return false;
        if (message == MeasureItem)
        {
            ref var item = ref *(MeasureItemData*)data;
            if (item.Type != MenuItem || item.Id == 0 || item.Id >= _labels.Length) return false;
            var dc = GetDC(_window);
            if (dc == 0) return false;
            var font = SelectObject(dc, _font);
            try
            {
                Rect bounds = default;
                var label = _labels[item.Id];
                DrawText(dc, label, label.Length, ref bounds, SingleLine | NoPrefix | 0x400);
                item.Width = (uint)(bounds.Right + Scale(46));
                item.Height = (uint)(item.Id == SeparatorId ? Scale(9) : Math.Max(Scale(29), bounds.Bottom + Scale(10)));
            }
            finally
            {
                SelectObject(dc, font);
                ReleaseDC(_window, dc);
            }
            return true;
        }
        if (message != DrawItem) return false;
        var draw = *(DrawItemData*)data;
        if (draw.Type != MenuItem || draw.Id == 0 || draw.Id >= _labels.Length) return false;
        Paint(draw);
        return true;
    }

    private void Paint(DrawItemData item)
    {
        var bounds = item.Bounds;
        FillRect(item.Dc, in bounds, (item.State & (Selected | Disabled)) == Selected ? _selection : _background);
        if (item.Id == SeparatorId)
        {
            bounds.Left += Scale(10);
            bounds.Right -= Scale(10);
            bounds.Top += (bounds.Bottom - bounds.Top) / 2;
            bounds.Bottom = bounds.Top + Scale(1);
            FillRect(item.Dc, in bounds, _separator);
            return;
        }

        var font = SelectObject(item.Dc, _font);
        var mode = SetBkMode(item.Dc, 1);
        var color = SetTextColor(item.Dc, (item.State & Disabled) != 0 ? 0x999999u : 0xF5F5F5);
        try
        {
            if ((item.State & Checked) != 0)
            {
                var check = bounds;
                check.Left += Scale(10);
                DrawText(item.Dc, "✓", 1, ref check, SingleLine | VerticallyCentered | NoPrefix);
            }
            bounds.Left += Scale(31);
            var label = _labels[item.Id];
            DrawText(item.Dc, label, label.Length, ref bounds, SingleLine | VerticallyCentered | NoPrefix);
        }
        finally
        {
            SetTextColor(item.Dc, color);
            SetBkMode(item.Dc, mode);
            SelectObject(item.Dc, font);
        }
    }

    public void Dispose()
    {
        DeleteObject(_font);
        DeleteObject(_separator);
        DeleteObject(_selection);
        DeleteObject(_background);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast { internal uint Size, Flags; internal nint Scheme; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MenuItemInfo
    {
        internal uint Size, Mask, Type, State, Id;
        internal nint Submenu, CheckedBitmap, UncheckedBitmap;
        internal nuint Data;
        internal nint Text;
        internal uint TextLength;
        internal nint ItemBitmap;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MenuInfo
    {
        internal uint Size, Mask, Style, MaxHeight;
        internal nint Background;
        internal uint HelpId;
        internal nuint Data;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MeasureItemData { internal uint Type, Control, Id, Width, Height; internal nuint Data; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DrawItemData
    {
        internal uint Type, Control, Id, Action, State;
        internal nint Item, Dc;
        internal Rect Bounds;
        internal nuint Data;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SystemParametersInfo(uint action, uint size, ref HighContrast contrast, uint flags);
    [DllImport("user32.dll", EntryPoint = "SetMenuItemInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetMenuItemInfo(nint menu, uint item, [MarshalAs(UnmanagedType.Bool)] bool byPosition, in MenuItemInfo info);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetMenuInfo(nint menu, in MenuInfo info);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] private static extern int FillRect(nint dc, in Rect rect, nint brush);
    [DllImport("user32.dll", EntryPoint = "DrawTextW", CharSet = CharSet.Unicode)] private static extern int DrawText(nint dc, string text, int count, ref Rect rect, uint format);
    [DllImport("gdi32.dll", EntryPoint = "CreateFontW", CharSet = CharSet.Unicode)]
    private static extern nint CreateFont(int height, int width, int rotation, int orientation, int weight, uint italic, uint underline,
        uint strikeOut, uint charSet, uint outputPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint obj);
}
