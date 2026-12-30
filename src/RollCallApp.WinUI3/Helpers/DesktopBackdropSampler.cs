#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// High-performance, zero-unsafe desktop backdrop sampler for Apple Liquid Glass:
/// - Cached top-down 32bpp CreateDIBSection + MemoryDC (zero per-frame GDI object churn, zero GetDIBits copy)
/// - Works with Win2D CanvasAlphaMode.Ignore (zero CPU alpha-fix loop; 1ns early-exit non-black probe)
/// - SIMD SequenceEqual dirty-frame detection (0 GPU SetPixelBytes uploads on static desktops/PPT slides)
/// - Dual-cadence capture: 32ms synchronous follow during window move/resize/drag + 120ms off-UI-thread
///   double-buffered background refresh while stationary (zero UI-thread hitches during 60-120fps rolling)
/// - Strictly clears WDA_EXCLUDEFROMCAPTURE when disabled or disposed.
/// </summary>
internal sealed class DesktopBackdropSampler : IDisposable
{
    private const uint WdaNone = 0x00000000;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const uint Srccopy = 0x00CC0020;
    private const uint DibRgbColors = 0;
    private const int MoveCaptureIntervalMs = 32;
    private const int StationaryAsyncIntervalMs = 120;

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
    private static extern nint CreateDIBSection(
        nint hdc,
        ref BITMAPINFO pbmi,
        uint iUsage,
        out nint ppvBits,
        nint hSection,
        uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint hdcDest, int x, int y, int cx, int cy, nint hdcSrc, int x1, int y1, uint rop);

    private readonly Window _window;
    private readonly DispatcherQueue _dispatcher;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _captureLock = new();
    private readonly DispatcherQueueTimer _stationaryTimer;

    private nint _hwnd;
    private nint _cachedMemDc;
    private nint _cachedDib;
    private nint _cachedPrevObj;
    private nint _cachedBitsPtr;
    private int _dibWidth;
    private int _dibHeight;

    private bool _excludeApplied;
    private bool _excludeFailed;
    private bool _stationaryPollingActive;
    private int _asyncCaptureInFlight;
    private bool _disposed;

    private byte[] _frontBuffer = Array.Empty<byte>();
    private byte[] _backBuffer = Array.Empty<byte>();
    private int _capturedWidth;
    private int _capturedHeight;
    private PointInt32 _lastPos;
    private SizeInt32 _lastSize;
    private long _lastCaptureMs = -10000;
    private bool _hasValidCapture;
    private long _captureGeneration;

    public event Action? BackdropUpdated;

    public int CapturedWidth => Volatile.Read(ref _capturedWidth);
    public int CapturedHeight => Volatile.Read(ref _capturedHeight);
    public byte[] CapturedBgraPixels => Volatile.Read(ref _frontBuffer);
    public bool HasValidCapture => Volatile.Read(ref _hasValidCapture);
    public long CaptureGeneration => Volatile.Read(ref _captureGeneration);

    public DesktopBackdropSampler(Window window)
    {
        _window = window;
        _dispatcher = window.DispatcherQueue;
        _stationaryTimer = _dispatcher.CreateTimer();
        _stationaryTimer.Interval = TimeSpan.FromMilliseconds(StationaryAsyncIntervalMs);
        _stationaryTimer.Tick += OnStationaryTimerTick;
    }

    public void SetStationaryPollingActive(bool active)
    {
        if (_disposed || _stationaryPollingActive == active)
        {
            return;
        }

        _stationaryPollingActive = active;
        if (active && !_excludeFailed)
        {
            _stationaryTimer.Start();
        }
        else
        {
            _stationaryTimer.Stop();
        }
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
                    _stationaryTimer.Stop();
                }
            }
            catch (Exception ex)
            {
                _excludeFailed = true;
                _stationaryTimer.Stop();
                AppLogger.Warn("DesktopBackdropSampler", "SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) unsupported.", ex);
            }
        }
        else
        {
            _stationaryTimer.Stop();
            if (_excludeApplied)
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
    }

    /// <summary>
    /// Refreshes the behind-window desktop BGRA snapshot synchronously when window geometry changed
    /// or explicitly forced (32ms cadence for smooth dragging), and returns the cached buffer immediately
    /// when stationary (refreshed asynchronously off the UI thread at 120ms when enabled).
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

        if (!TryReadWindowGeometry(out PointInt32 pos, out SizeInt32 size))
        {
            return false;
        }

        bool geometryChanged = pos.X != _lastPos.X || pos.Y != _lastPos.Y ||
                               size.Width != _lastSize.Width || size.Height != _lastSize.Height;
        long nowMs = _clock.ElapsedMilliseconds;

        // When stationary and we already have a valid capture, avoid blocking the UI thread
        // during 60-120fps animations; background stationary polling handles dynamic behind-window video/PPT!
        if (!force && !geometryChanged && HasValidCapture)
        {
            if (!_stationaryPollingActive && !highFrequency && (nowMs - _lastCaptureMs) >= 750)
            {
                QueueBackgroundCapture(pos, size);
            }

            return true;
        }

        if (!force && HasValidCapture && (nowMs - _lastCaptureMs) < MoveCaptureIntervalMs)
        {
            return true;
        }

        _lastCaptureMs = nowMs;
        _lastPos = pos;
        _lastSize = size;
        CaptureCore(pos, size, out _);
        return HasValidCapture;
    }

    private void OnStationaryTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed || !_stationaryPollingActive || !_excludeApplied || _excludeFailed)
        {
            sender.Stop();
            return;
        }

        if (!TryReadWindowGeometry(out PointInt32 pos, out SizeInt32 size))
        {
            return;
        }

        // If window is moving/dragging, synchronous AppWindow.Changed / OnCanvasDraw handles it at 32ms
        if (WindowHelper.IsPrimaryMouseButtonPressed())
        {
            return;
        }

        long nowMs = _clock.ElapsedMilliseconds;
        if ((nowMs - _lastCaptureMs) < StationaryAsyncIntervalMs - 10)
        {
            return;
        }

        QueueBackgroundCapture(pos, size);
    }

    private void QueueBackgroundCapture(PointInt32 pos, SizeInt32 size)
    {
        if (_disposed || Interlocked.CompareExchange(ref _asyncCaptureInFlight, 1, 0) != 0)
        {
            return;
        }

        _lastCaptureMs = _clock.ElapsedMilliseconds;
        _ = Task.Run(() =>
        {
            bool changed = false;
            try
            {
                if (!_disposed && _excludeApplied && !_excludeFailed)
                {
                    CaptureCore(pos, size, out changed);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DesktopBackdropSampler", "Async stationary BitBlt failed.", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _asyncCaptureInFlight, 0);
            }

            if (changed && !_disposed)
            {
                _ = _dispatcher.TryEnqueue(() =>
                {
                    if (!_disposed)
                    {
                        BackdropUpdated?.Invoke();
                    }
                });
            }
        });
    }

    private bool TryReadWindowGeometry(out PointInt32 pos, out SizeInt32 size)
    {
        pos = default;
        size = default;
        AppWindow? appWindow;
        try
        {
            appWindow = _window.AppWindow;
        }
        catch
        {
            return false;
        }

        if (appWindow is null || !appWindow.IsVisible)
        {
            return false;
        }

        pos = appWindow.Position;
        size = appWindow.Size;
        return size.Width > 4 && size.Height > 4 && size.Width <= 3840 && size.Height <= 2160;
    }

    private void CaptureCore(PointInt32 pos, SizeInt32 size, out bool pixelDataChanged)
    {
        pixelDataChanged = false;
        lock (_captureLock)
        {
            if (_disposed)
            {
                return;
            }

            nint screenDc = GetDC(0);
            if (screenDc == 0)
            {
                return;
            }

            try
            {
                if (!EnsureDibSectionLocked(screenDc, size.Width, size.Height))
                {
                    return;
                }

                if (!BitBlt(_cachedMemDc, 0, 0, size.Width, size.Height, screenDc, pos.X, pos.Y, Srccopy))
                {
                    return;
                }

                int byteCount = size.Width * size.Height * 4;
                if (_backBuffer.Length != byteCount)
                {
                    _backBuffer = new byte[byteCount];
                }

                Marshal.Copy(_cachedBitsPtr, _backBuffer, 0, byteCount);

                // Early-exit non-black probe (breaks on pixel 0 on any real desktop; ~1ns instead of full-buffer alpha loop)
                if (!HasAnyNonBlackPixel(_backBuffer, byteCount))
                {
                    Volatile.Write(ref _hasValidCapture, false);
                    return;
                }

                byte[] currentFront = Volatile.Read(ref _frontBuffer);
                bool sameDims = Volatile.Read(ref _capturedWidth) == size.Width &&
                                Volatile.Read(ref _capturedHeight) == size.Height;
                if (sameDims &&
                    Volatile.Read(ref _hasValidCapture) &&
                    currentFront.Length == byteCount &&
                    _backBuffer.AsSpan(0, byteCount).SequenceEqual(currentFront.AsSpan(0, byteCount)))
                {
                    // Static desktop behind window -> zero GPU SetPixelBytes upload & zero repaint!
                    return;
                }

                // Swap double buffers cleanly (zero allocation on steady state)
                if (currentFront.Length != byteCount)
                {
                    currentFront = new byte[byteCount];
                }

                (_backBuffer, currentFront) = (currentFront, _backBuffer);
                Volatile.Write(ref _frontBuffer, currentFront);
                Volatile.Write(ref _capturedWidth, size.Width);
                Volatile.Write(ref _capturedHeight, size.Height);
                Volatile.Write(ref _hasValidCapture, true);
                Interlocked.Increment(ref _captureGeneration);
                pixelDataChanged = true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DesktopBackdropSampler", "Desktop BitBlt capture failed; falling back to translucent glass.", ex);
                Volatile.Write(ref _hasValidCapture, false);
            }
            finally
            {
                ReleaseDC(0, screenDc);
            }
        }
    }

    private bool EnsureDibSectionLocked(nint screenDc, int width, int height)
    {
        if (_cachedMemDc != 0 && _cachedDib != 0 && _cachedBitsPtr != 0 && _dibWidth == width && _dibHeight == height)
        {
            return true;
        }

        ReleaseDibResourcesLocked();

        nint memDc = CreateCompatibleDC(screenDc);
        if (memDc == 0)
        {
            return false;
        }

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down BGRA DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            }
        };

        nint dib = CreateDIBSection(memDc, ref bmi, DibRgbColors, out nint bitsPtr, 0, 0);
        if (dib == 0 || bitsPtr == 0)
        {
            if (dib != 0) DeleteObject(dib);
            DeleteDC(memDc);
            return false;
        }

        nint prevObj = SelectObject(memDc, dib);
        _cachedMemDc = memDc;
        _cachedDib = dib;
        _cachedPrevObj = prevObj;
        _cachedBitsPtr = bitsPtr;
        _dibWidth = width;
        _dibHeight = height;
        return true;
    }

    private void ReleaseDibResourcesLocked()
    {
        if (_cachedPrevObj != 0 && _cachedMemDc != 0)
        {
            SelectObject(_cachedMemDc, _cachedPrevObj);
            _cachedPrevObj = 0;
        }

        if (_cachedDib != 0)
        {
            DeleteObject(_cachedDib);
            _cachedDib = 0;
        }

        if (_cachedMemDc != 0)
        {
            DeleteDC(_cachedMemDc);
            _cachedMemDc = 0;
        }

        _cachedBitsPtr = 0;
        _dibWidth = 0;
        _dibHeight = 0;
    }

    private static bool HasAnyNonBlackPixel(byte[] bgra, int byteCount)
    {
        // Stride-sample first for instant hit on real desktops, then full scan only if stride was all black
        int stride = Math.Max(4, (byteCount / 64) & ~3);
        for (int i = 0; i < byteCount; i += stride)
        {
            if ((bgra[i] | bgra[i + 1] | bgra[i + 2]) != 0)
            {
                return true;
            }
        }

        for (int i = 0; i < byteCount; i += 4)
        {
            if ((bgra[i] | bgra[i + 1] | bgra[i + 2]) != 0)
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _stationaryPollingActive = false;
        _stationaryTimer.Stop();
        _stationaryTimer.Tick -= OnStationaryTimerTick;
        SetCaptureExclusionEnabled(false);

        lock (_captureLock)
        {
            _disposed = true;
            ReleaseDibResourcesLocked();
            Volatile.Write(ref _hasValidCapture, false);
            Volatile.Write(ref _frontBuffer, Array.Empty<byte>());
            _backBuffer = Array.Empty<byte>();
        }
    }
}
