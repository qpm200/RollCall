#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Captures the real Windows desktop pixels directly behind a floating WinUI 3 Liquid Glass window
/// using <c>SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)</c> + synchronous GDI <c>BitBlt</c>
/// so the Win2D HLSL PixelShaderEffect can refract live underlying PPT slides, browsers, and wallpapers
/// without ever capturing the RollCall window itself (zero feedback loop) and without async buffer races.
/// </summary>
internal sealed class DesktopBackdropSampler : IDisposable
{
    private const uint WdaNone = 0x00000000;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const uint Srccopy = 0x00CC0020;
    private const uint DibRgbColors = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleBitmap(nint hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint hdcDest, int x, int y, int cx, int cy, nint hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        nint hdc,
        nint hbm,
        uint start,
        uint cLines,
        [Out] byte[] lpvBits,
        ref BITMAPINFO lpbmi,
        uint usage);

    private readonly Window _window;
    private readonly object _captureLock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private nint _hwnd;
    private bool _excludeApplied;
    private bool _excludeFailed;
    private bool _disposed;

    private byte[] _pixelBuffer = Array.Empty<byte>();
    private int _capturedWidth;
    private int _capturedHeight;
    private PointInt32 _lastPos;
    private SizeInt32 _lastSize;
    private long _lastCaptureMs = -10000;
    private bool _hasValidCapture;

    public int CapturedWidth => _capturedWidth;
    public int CapturedHeight => _capturedHeight;
    public byte[] CapturedBgraPixels => _pixelBuffer;
    public bool HasValidCapture => _hasValidCapture;
    public long CaptureGeneration { get; private set; }

    public DesktopBackdropSampler(Window window)
    {
        _window = window;
    }

    public void SetCaptureExclusionEnabled(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _hwnd = WindowNative.GetWindowHandle(_window);
        if (_hwnd == 0)
        {
            return;
        }

        if (enabled)
        {
            if (_excludeApplied || _excludeFailed)
            {
                return;
            }

            try
            {
                bool ok = SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture);
                if (ok)
                {
                    _excludeApplied = true;
                }
                else
                {
                    _excludeFailed = true;
                }
            }
            catch (Exception ex)
            {
                _excludeFailed = true;
                AppLogger.Warn("DesktopBackdropSampler", "SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) unsupported.", ex);
            }
        }
        else if (_excludeApplied)
        {
            try
            {
                SetWindowDisplayAffinity(_hwnd, WdaNone);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DesktopBackdropSampler", "Failed clearing WDA_EXCLUDEFROMCAPTURE.", ex);
            }

            _excludeApplied = false;
        }
    }

    /// <summary>
    /// Refreshes the behind-window desktop BGRA snapshot synchronously when moved, resized,
    /// forced, or after the refresh interval. Never skips when window geometry changed or forced.
    /// </summary>
    public bool TryRefresh(bool highFrequency, bool force = false)
    {
        if (_disposed || _excludeFailed)
        {
            return false;
        }

        if (!_excludeApplied)
        {
            SetCaptureExclusionEnabled(true);
            if (!_excludeApplied)
            {
                return false;
            }
        }

        AppWindow? appWindow;
        try
        {
            appWindow = _window.AppWindow;
        }
        catch
        {
            return false;
        }

        if (appWindow is null)
        {
            return false;
        }

        PointInt32 pos = appWindow.Position;
        SizeInt32 size = appWindow.Size;
        if (size.Width <= 4 || size.Height <= 4 || size.Width > 3840 || size.Height > 2160)
        {
            return false;
        }

        lock (_captureLock)
        {
            if (_disposed)
            {
                return false;
            }

            bool geometryChanged = pos.X != _lastPos.X || pos.Y != _lastPos.Y ||
                                   size.Width != _lastSize.Width || size.Height != _lastSize.Height;
            long nowMs = _clock.ElapsedMilliseconds;
            long minIntervalMs = highFrequency ? 16 : 450;
            if (!force && !geometryChanged && _hasValidCapture && (nowMs - _lastCaptureMs) < minIntervalMs)
            {
                return true;
            }

            _lastCaptureMs = nowMs;
            _lastPos = pos;
            _lastSize = size;

            nint screenDc = GetDC(0);
            if (screenDc == 0)
            {
                return false;
            }

            nint memDc = 0;
            nint bmp = 0;
            nint prevObj = 0;
            try
            {
                memDc = CreateCompatibleDC(screenDc);
                if (memDc == 0)
                {
                    return false;
                }

                bmp = CreateCompatibleBitmap(screenDc, size.Width, size.Height);
                if (bmp == 0)
                {
                    return false;
                }

                prevObj = SelectObject(memDc, bmp);
                if (!BitBlt(memDc, 0, 0, size.Width, size.Height, screenDc, pos.X, pos.Y, Srccopy))
                {
                    return false;
                }

                int byteCount = size.Width * size.Height * 4;
                if (_pixelBuffer.Length != byteCount)
                {
                    _pixelBuffer = new byte[byteCount];
                }

                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = size.Width,
                        biHeight = -size.Height, // top-down DIB
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0 // BI_RGB
                    }
                };

                int lines = GetDIBits(memDc, bmp, 0, (uint)size.Height, _pixelBuffer, ref bmi, DibRgbColors);
                if (lines <= 0)
                {
                    return false;
                }

                // Force alpha channel opaque (GDI BitBlt leaves alpha 0 on desktop pixels) and detect headless blank captures
                bool hasNonBlackPixel = false;
                for (int i = 0; i < byteCount; i += 4)
                {
                    if (!hasNonBlackPixel && (_pixelBuffer[i] | _pixelBuffer[i + 1] | _pixelBuffer[i + 2]) != 0)
                    {
                        hasNonBlackPixel = true;
                    }

                    _pixelBuffer[i + 3] = 255;
                }

                if (!hasNonBlackPixel)
                {
                    _hasValidCapture = false;
                    return false;
                }

                _capturedWidth = size.Width;
                _capturedHeight = size.Height;
                _hasValidCapture = true;
                CaptureGeneration++;
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DesktopBackdropSampler", "Desktop BitBlt capture failed; falling back to translucent glass.", ex);
                _hasValidCapture = false;
                return false;
            }
            finally
            {
                if (prevObj != 0 && memDc != 0) SelectObject(memDc, prevObj);
                if (bmp != 0) DeleteObject(bmp);
                if (memDc != 0) DeleteDC(memDc);
                ReleaseDC(0, screenDc);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        SetCaptureExclusionEnabled(false);
        lock (_captureLock)
        {
            _disposed = true;
            _hasValidCapture = false;
            _pixelBuffer = Array.Empty<byte>();
        }
    }
}
