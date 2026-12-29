// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace O5Kit.Input.OS.Impl;

/// <summary>Linux cursor access via X11. No-op on Wayland without XWayland.</summary>
public sealed class LinuxOsApi : OsApi, IDisposable {
    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(string? displayStr);
    [DllImport("libX11.so.6")]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport("libX11.so.6")]
    private static extern int XWarpPointer(IntPtr display, IntPtr srcWindow, IntPtr dstWindow, int srcX, int srcY, uint srcWidth, uint srcHeight, int dstX, int dstY);
    [DllImport("libX11.so.6")]
    private static extern int XFlush(IntPtr display);
    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern bool XQueryPointer(IntPtr display, IntPtr window, out IntPtr rootReturn, out IntPtr childReturn, out int rootXReturn, out int rootYReturn, out int winXReturn, out int winYReturn, out uint maskReturn);

    private const int RetryDelayMs = 5000;

    // One connection must not be used from two threads at once: Xlib is not initialized for threading here.
    private readonly object _gate = new();
    private IntPtr _display;
    private IntPtr _root;
    private bool _openFailed;
    private int _failedAt;

    /// <inheritdoc/>
    public override void SetCursorPosition(int x, int y) {
        lock (_gate) {
            if (!EnsureDisplay()) {
                return;
            }

            XWarpPointer(_display, IntPtr.Zero, _root, 0, 0, 0, 0, x, y);
            XFlush(_display);
        }
    }

    /// <inheritdoc/>
    public override Vector2Int GetCursorPosition() {
        lock (_gate) {
            if (!EnsureDisplay()) {
                return Vector2Int.zero;
            }

            XQueryPointer(_display, _root, out _, out _, out int rootX, out int rootY, out _, out _, out _);
            return new Vector2Int(rootX, rootY);
        }
    }

    // Opened on first use and kept: connecting costs a socket handshake per call. A failed open is retried after a delay.
    private bool EnsureDisplay() {
        if (_display != IntPtr.Zero) {
            return true;
        }

        if (_openFailed && unchecked(Environment.TickCount - _failedAt) < RetryDelayMs) {
            return false;
        }

        try {
            _display = XOpenDisplay(null);
        } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) {
            _display = IntPtr.Zero;
        }

        _openFailed = _display == IntPtr.Zero;
        if (_openFailed) {
            _failedAt = Environment.TickCount;
            return false;
        }

        _root = XDefaultRootWindow(_display);
        return true;
    }

    /// <summary>Closes the X11 connection. The next cursor call opens a new one.</summary>
    public void Dispose() {
        lock (_gate) {
            if (_display == IntPtr.Zero) {
                return;
            }

            XCloseDisplay(_display);
            _display = _root = IntPtr.Zero;
        }
    }
}
