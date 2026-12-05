// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Vaela.Backgrounds
{
    // What a layer draws into and a host stacks: one window behind the desktop icons (BgWindow), or
    // a stand-in in the self-tests. Window state belongs to the desktop thread; the drawing members
    // may be called from any thread.
    internal interface IBgSurface
    {
        IntPtr Handle { get; }
        int Width { get; }
        int Height { get; }
        bool Alive { get; }
        bool Visible { get; }
        int Alpha { get; }                 // the constant alpha last set, -1 before any

        // Desktop thread
        void SetAlpha(byte a);
        void Show();
        void Hide();
        void Move(RECT clientRect);        // client coordinates of the parent; the size never changes
        void PlaceBelow(IntPtr after);     // IntPtr.Zero: the top of its siblings
        void Dispose();

        // Any thread
        bool Write(int[] px, int w, int h);                                                   // whole picture, shown at once
        bool Draw(IntPtr pixels, int w, int h, int rowPixels, bool bottomUp, RECT dst, bool clear); // shown on Present
        bool Draw(int[] px, int w, int h, RECT dst, bool clear);
        void Present();
    }

    // One surface of a host: a layered child window of the desktop (Progman, or the wallpaper
    // WorkerW before 24H2), click-through, disabled and never activated, that shows a 32-bit DIB
    // through GDI with one constant alpha. On Windows 11 24H2 Progman has no redirection bitmap and
    // DWM composes only layered children painted with GDI there (WPF content stays invisible, in any
    // render mode), so every background is drawn into this DIB.
    // Created, moved, shown and destroyed on the desktop thread; drawn into from any thread under Sync.
    internal sealed class BgWindow : IBgSurface
    {
        const string SurfaceClass = "Vaela.Backgrounds.Surface";
        const string EventsClass = "Vaela.Backgrounds.Events";
        static readonly BgNative.WndProc proc = Proc;   // static: the registered classes keep its address
        static readonly Dictionary<IntPtr, BgWindow> live = new Dictionary<IntPtr, BgWindow>();
        static readonly object liveGate = new object();
        static bool registered;
        static IntPtr eventsHwnd;
        static Action<int, IntPtr, IntPtr> eventsSink;

        public readonly object Sync = new object();
        IntPtr handle;
        public int Width { get; private set; }
        public int Height { get; private set; }
        public bool Solid { get; private set; }      // the black backing: paints black, needs no bitmap
        IntPtr memDC, bitmap, oldBitmap, bits;
        bool disposed;
        bool visible;
        int alpha = -1;

        BgWindow() { }

        public IntPtr Handle { get { lock (Sync) return handle; } }

        static IntPtr Instance { get { return Native.GetModuleHandle(null); } }

        static void Register()
        {
            if (registered) return;
            foreach (var name in new[] { SurfaceClass, EventsClass })
            {
                var wc = new BgNative.WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf(typeof(BgNative.WNDCLASSEX)), lpfnWndProc = proc, hInstance = Instance, lpszClassName = name
                };
                if (BgNative.RegisterClassEx(ref wc) == 0)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != BgNative.ERROR_CLASS_ALREADY_EXISTS) throw new Win32Exception(error, "Registering the window class " + name);
                }
            }
            registered = true;
        }

        // A hidden, fully transparent surface at rect (client coordinates of parent).
        public static BgWindow Create(IntPtr parent, RECT rect, bool solid)
        {
            Register();
            int w = Math.Max(1, rect.Width), h = Math.Max(1, rect.Height);
            var hwnd = BgNative.CreateWindowEx(
                BgNative.WS_EX_LAYERED | BgNative.WS_EX_TRANSPARENT | BgNative.WS_EX_NOACTIVATE | BgNative.WS_EX_NOPARENTNOTIFY,
                SurfaceClass, solid ? "Vaela background backing" : "Vaela background", BgNative.WS_CHILD | BgNative.WS_DISABLED | BgNative.WS_CLIPSIBLINGS,
                rect.Left, rect.Top, w, h, parent, IntPtr.Zero, Instance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Creating a background window on the desktop");
            var win = new BgWindow { handle = hwnd, Width = w, Height = h, Solid = solid };
            try
            {
                win.SetAlpha(0);
                if (!solid) win.Allocate();
            }
            catch
            {
                BgNative.DestroyWindow(hwnd);
                win.FreeBitmap();
                throw;
            }
            lock (liveGate) live[hwnd] = win;
            return win;
        }

        void Allocate()
        {
            lock (Sync)
            {
                memDC = BgNative.CreateCompatibleDC(IntPtr.Zero);
                if (memDC == IntPtr.Zero) throw new Win32Exception("CreateCompatibleDC failed");
                var bmi = BgNative.BITMAPINFOHEADER.Top32(Width, Height);
                bitmap = BgNative.CreateDIBSection(memDC, ref bmi, BgNative.DIB_RGB_COLORS, out bits, IntPtr.Zero, 0);
                if (bitmap == IntPtr.Zero) throw new OutOfMemoryException("No memory for a " + Width + "x" + Height + " background bitmap");
                oldBitmap = BgNative.SelectObject(memDC, bitmap);
                BgNative.SetStretchBltMode(memDC, BgNative.COLORONCOLOR);
                BgNative.PatBlt(memDC, 0, 0, Width, Height, BgNative.BLACKNESS);
            }
        }

        void FreeBitmap()
        {
            lock (Sync)
            {
                if (memDC != IntPtr.Zero)
                {
                    if (oldBitmap != IntPtr.Zero) BgNative.SelectObject(memDC, oldBitmap);
                    BgNative.DeleteDC(memDC);
                }
                if (bitmap != IntPtr.Zero) BgNative.DeleteObject(bitmap);
                memDC = bitmap = oldBitmap = bits = IntPtr.Zero;
            }
        }

        public bool Alive { get { var h = Handle; return h != IntPtr.Zero && Native.IsWindow(h); } }

        // ---- Drawing (any thread) ------------------------------------------------------------

        // Replaces the whole picture (w x h opaque pixels) and shows it.
        public bool Write(int[] px, int w, int h)
        {
            lock (Sync)
            {
                if (disposed || bits == IntPtr.Zero || w != Width || h != Height || px == null || px.Length < w * h) return false;
                BgNative.GdiFlush();
                Marshal.Copy(px, 0, bits, w * h);
                PresentLocked();
                return true;
            }
        }

        // Draws a frame of 32-bit pixels (rows rowPixels apart; bottomUp: the first row in memory is
        // the bottom one) into dst with GDI, for frames of about dst's size (GDI repeats or drops
        // pixels when it scales). Not shown until Present. clear: paint the bitmap black first.
        public bool Draw(IntPtr pixels, int w, int h, int rowPixels, bool bottomUp, RECT dst, bool clear)
        {
            lock (Sync)
            {
                if (disposed || memDC == IntPtr.Zero || pixels == IntPtr.Zero || w <= 0 || h <= 0) return false;
                if (clear) BgNative.PatBlt(memDC, 0, 0, Width, Height, BgNative.BLACKNESS);
                var bmi = new BgNative.BITMAPINFOHEADER { biSize = 40, biWidth = rowPixels, biHeight = bottomUp ? h : -h, biPlanes = 1, biBitCount = 32 };
                BgNative.StretchDIBits(memDC, dst.Left, dst.Top, dst.Width, dst.Height, 0, 0, w, h, pixels, ref bmi, BgNative.DIB_RGB_COLORS, BgNative.SRCCOPY);
                return true;
            }
        }

        // Draws w x h opaque pixels scaled smoothly into dst (BgWic: bilinear when enlarging,
        // averaging when shrinking), clipped to the bitmap. Not shown until Present.
        public bool Draw(int[] px, int w, int h, RECT dst, bool clear)
        {
            if (px == null || w <= 0 || h <= 0 || px.Length < w * h) return false;
            lock (Sync)
            {
                if (disposed || memDC == IntPtr.Zero || bits == IntPtr.Zero) return false;
                if (clear) BgNative.PatBlt(memDC, 0, 0, Width, Height, BgNative.BLACKNESS);
                BgNative.GdiFlush();   // GDI is done with the bitmap before its bits are written
                if (BgWic.Scale(px, w, h, bits, Width * 4, Width, Height, dst)) return true;
            }
            // Without WIC: GDI.
            var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
            try { return Draw(pin.AddrOfPinnedObject(), w, h, w, false, dst, false); }
            finally { pin.Free(); }
        }

        public void Present()
        {
            lock (Sync) PresentLocked();
        }

        void PresentLocked()
        {
            if (disposed || handle == IntPtr.Zero) return;
            var hdc = BgNative.GetDC(handle);
            if (hdc == IntPtr.Zero) return;
            try
            {
                if (Solid || memDC == IntPtr.Zero) BgNative.PatBlt(hdc, 0, 0, Width, Height, BgNative.BLACKNESS);
                else BgNative.BitBlt(hdc, 0, 0, Width, Height, memDC, 0, 0, BgNative.SRCCOPY);
            }
            finally { BgNative.ReleaseDC(handle, hdc); }
        }

        void Paint(IntPtr hdc, RECT r)
        {
            lock (Sync)
            {
                if (Solid || memDC == IntPtr.Zero || disposed) BgNative.PatBlt(hdc, r.Left, r.Top, r.Width, r.Height, BgNative.BLACKNESS);
                else BgNative.BitBlt(hdc, r.Left, r.Top, r.Width, r.Height, memDC, r.Left, r.Top, BgNative.SRCCOPY);
            }
        }

        // ---- Window state (desktop thread) ------------------------------------------------------

        public int Alpha { get { return alpha; } }

        public void SetAlpha(byte a)
        {
            var h = Handle;
            if (h == IntPtr.Zero || a == alpha) return;
            if (BgNative.SetLayeredWindowAttributes(h, 0, a, BgNative.LWA_ALPHA)) alpha = a;
        }

        public void Show()
        {
            var h = Handle;
            if (h == IntPtr.Zero || visible) return;
            visible = true;
            Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_SHOWWINDOW);
        }

        public void Hide()
        {
            var h = Handle;
            if (h == IntPtr.Zero || !visible) return;
            visible = false;
            Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_HIDEWINDOW);
        }

        public bool Visible { get { return visible; } }

        // Moves to rect (client coordinates of the parent); the size never changes.
        public void Move(RECT rect)
        {
            var h = Handle;
            if (h == IntPtr.Zero) return;
            Native.SetWindowPos(h, IntPtr.Zero, rect.Left, rect.Top, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }

        // Puts this window right below after (IntPtr.Zero: the top of its siblings).
        public void PlaceBelow(IntPtr after)
        {
            var h = Handle;
            if (h == IntPtr.Zero) return;
            Native.SetWindowPos(h, after, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }

        public void Dispose()
        {
            IntPtr h;
            lock (Sync)
            {
                if (disposed) return;
                disposed = true;
                h = handle;
                handle = IntPtr.Zero;
            }
            FreeBitmap();
            if (h == IntPtr.Zero) return;
            lock (liveGate) live.Remove(h);
            try { if (Native.IsWindow(h)) BgNative.DestroyWindow(h); }
            catch (Exception e) { Log.Error("Backgrounds: destroying a window", e); }
        }

        // ---- The hidden window that hears TaskbarCreated and setting changes ---------------------

        public static IntPtr CreateEventWindow(Action<int, IntPtr, IntPtr> sink, int taskbarCreated)
        {
            Register();
            eventsSink = sink;
            var h = BgNative.CreateWindowEx(BgNative.WS_EX_TOOLWINDOW | BgNative.WS_EX_NOACTIVATE, EventsClass, "Vaela backgrounds",
                BgNative.WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, Instance, IntPtr.Zero);
            if (h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Creating the backgrounds event window");
            eventsHwnd = h;
            // When Vaela runs elevated, Explorer's broadcast would otherwise be filtered out.
            if (taskbarCreated != 0) BgNative.ChangeWindowMessageFilterEx(h, taskbarCreated, BgNative.MSGFLT_ALLOW, IntPtr.Zero);
            return h;
        }

        public static void DestroyEventWindow()
        {
            var h = eventsHwnd;
            eventsHwnd = IntPtr.Zero;
            eventsSink = null;
            if (h != IntPtr.Zero) BgNative.DestroyWindow(h);
        }

        static IntPtr Proc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (hwnd == eventsHwnd && hwnd != IntPtr.Zero)
                {
                    var sink = eventsSink;
                    if (sink != null) sink(msg, wParam, lParam);
                    return BgNative.DefWindowProc(hwnd, msg, wParam, lParam);
                }
                switch (msg)
                {
                    case BgNative.WM_NCHITTEST: return new IntPtr(BgNative.HTTRANSPARENT);
                    case BgNative.WM_MOUSEACTIVATE: return new IntPtr(BgNative.MA_NOACTIVATE);
                    case BgNative.WM_ERASEBKGND: return new IntPtr(1);
                    case BgNative.WM_PAINT:
                        {
                            BgWindow w;
                            lock (liveGate) live.TryGetValue(hwnd, out w);
                            BgNative.PAINTSTRUCT ps;
                            var hdc = BgNative.BeginPaint(hwnd, out ps);
                            try
                            {
                                if (hdc != IntPtr.Zero)
                                {
                                    if (w != null) w.Paint(hdc, ps.rcPaint);
                                    else BgNative.PatBlt(hdc, ps.rcPaint.Left, ps.rcPaint.Top, ps.rcPaint.Width, ps.rcPaint.Height, BgNative.BLACKNESS);
                                }
                            }
                            finally { BgNative.EndPaint(hwnd, ref ps); }
                            return IntPtr.Zero;
                        }
                    case BgNative.WM_DESTROY:
                        {
                            // Also when Explorer exits and takes its children along.
                            BgWindow w;
                            lock (liveGate) { if (live.TryGetValue(hwnd, out w)) live.Remove(hwnd); }
                            if (w != null) lock (w.Sync) { if (w.handle == hwnd) w.handle = IntPtr.Zero; }
                            break;
                        }
                }
            }
            catch (Exception e) { Log.Error("Backgrounds window procedure", e); }
            return BgNative.DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }
}
