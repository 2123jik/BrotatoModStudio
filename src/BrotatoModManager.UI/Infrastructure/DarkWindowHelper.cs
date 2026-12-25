using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace BrotatoModManager.UI.Infrastructure;

public static class DarkWindowHelper
{
    private const int GCLP_HBRBACKGROUND = -10;
    private const int WM_ERASEBKGND = 0x0014;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;

    // Win32 COLORREF is BGR: 0x00BBGGRR
    private const int BgDeepColorRef = 0x0017100D;   // #0D1017
    private const int CaptionColorRef = 0x00231914;  // #141923
    private const int BorderColorRef = 0x003D2C24;   // #242C3D

    private static readonly IntPtr DarkBrush = CreateSolidBrush(BgDeepColorRef);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(int crColor);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
    private static extern IntPtr SetClassLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetClassLongW")]
    private static extern int SetClassLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void Apply(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = 1;
            int caption = CaptionColorRef;
            int border = BorderColorRef;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));

            if (IntPtr.Size == 8) SetClassLongPtr64(hwnd, GCLP_HBRBACKGROUND, DarkBrush);
            else SetClassLong32(hwnd, GCLP_HBRBACKGROUND, DarkBrush.ToInt32());

            HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr _, int msg, IntPtr wParam, IntPtr _, ref bool handled) =>
            {
                if (msg == WM_ERASEBKGND && wParam != IntPtr.Zero && GetClientRect(hwnd, out var rc))
                {
                    FillRect(wParam, ref rc, DarkBrush);
                    handled = true;
                    return new IntPtr(1);
                }
                return IntPtr.Zero;
            });
        }
        catch { }
    }
}