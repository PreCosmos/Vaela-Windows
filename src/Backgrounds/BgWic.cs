// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Vaela.Backgrounds
{
    // Smooth scaling with WIC's bitmap scaler, from managed pixels straight into a bitmap (a
    // surface's DIB): bilinear when enlarging, Fant (averaging) when shrinking. Enlarging a small
    // picture to a whole monitor takes a millisecond or two (measured: 480x270 to 3840x2160, about
    // 2 ms), where a managed resample takes several times longer and GDI's COLORONCOLOR only repeats
    // pixels. WIC copies the source first, so a large one costs more (3840x2160: about 15 ms).
    // Runs on the layers' threads (STA or MTA alike); each keeps its own factory and lets it go when
    // it ends (ReleaseThread). Memory only; self-tested.
    internal static class BgWic
    {
        [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IWICImagingFactory
        {
            // Only the methods used are declared with their parameters; the rest keep the order.
            [PreserveSig] int CreateDecoderFromFilename_();
            [PreserveSig] int CreateDecoderFromStream_();
            [PreserveSig] int CreateDecoderFromFileHandle_();
            [PreserveSig] int CreateComponentInfo_();
            [PreserveSig] int CreateDecoder_();
            [PreserveSig] int CreateEncoder_();
            [PreserveSig] int CreatePalette_();
            [PreserveSig] int CreateFormatConverter_();
            [PreserveSig] int CreateBitmapScaler(out IWICBitmapScaler scaler);
            [PreserveSig] int CreateBitmapClipper_();
            [PreserveSig] int CreateBitmapFlipRotator_();
            [PreserveSig] int CreateStream_();
            [PreserveSig] int CreateColorContext_();
            [PreserveSig] int CreateColorTransformer_();
            [PreserveSig] int CreateBitmap_();
            [PreserveSig] int CreateBitmapFromSource_();
            [PreserveSig] int CreateBitmapFromSourceRect_();
            [PreserveSig] int CreateBitmapFromMemory(int width, int height, [In] ref Guid format, int stride, int size, IntPtr buffer, out IWICBitmapSource bitmap);
        }

        [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IWICBitmapSource
        {
            [PreserveSig] int GetSize(out int width, out int height);
            [PreserveSig] int GetPixelFormat(out Guid format);
            [PreserveSig] int GetResolution(out double x, out double y);
            [PreserveSig] int CopyPalette(IntPtr palette);
            [PreserveSig] int CopyPixels(IntPtr rect, int stride, int size, IntPtr buffer);
        }

        [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IWICBitmapScaler
        {
            [PreserveSig] int GetSize(out int width, out int height);
            [PreserveSig] int GetPixelFormat(out Guid format);
            [PreserveSig] int GetResolution(out double x, out double y);
            [PreserveSig] int CopyPalette(IntPtr palette);
            [PreserveSig] int CopyPixels(IntPtr rect, int stride, int size, IntPtr buffer);
            [PreserveSig] int Initialize(IWICBitmapSource source, int width, int height, int mode);
        }

        const int Linear = 1, Fant = 3;   // WICBitmapInterpolationMode
        static readonly Guid FactoryClass = new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a");
        static readonly Guid Bgra32 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90f");   // GUID_WICPixelFormat32bppBGRA

        [ThreadStatic] static IWICImagingFactory factory;
        [ThreadStatic] static bool unavailable;
        static int warned;

        // Draws src (sw x sh opaque pixels, top row first) scaled into the rectangle place of a
        // dw x dh top-down 32-bit bitmap at dst whose rows are dstStride bytes apart, clipped to it;
        // the rest of dst stays as it is. False when WIC cannot be used (the caller scales otherwise).
        public static bool Scale(int[] src, int sw, int sh, IntPtr dst, int dstStride, int dw, int dh, RECT place)
        {
            if (src == null || sw <= 0 || sh <= 0 || src.Length < sw * sh || dst == IntPtr.Zero || dstStride < dw * 4) return false;
            var vis = place.Intersect(new RECT(0, 0, dw, dh));
            if (vis.IsEmpty) return true;
            IntPtr to = BgNative.Offset(dst, (long)vis.Top * dstStride + (long)vis.Left * 4);
            if (place.Width == sw && place.Height == sh)
            {
                // The same size: the visible rows are copied.
                for (int y = 0; y < vis.Height; y++)
                    Marshal.Copy(src, (vis.Top - place.Top + y) * sw + (vis.Left - place.Left), BgNative.Offset(to, (long)y * dstStride), vis.Width);
                return true;
            }
            var f = Factory();
            if (f == null) return false;
            var pin = GCHandle.Alloc(src, GCHandleType.Pinned);
            IWICBitmapSource bitmap = null;
            IWICBitmapScaler scaler = null;
            IntPtr rect = IntPtr.Zero;
            try
            {
                var format = Bgra32;
                Check(f.CreateBitmapFromMemory(sw, sh, ref format, sw * 4, sw * sh * 4, pin.AddrOfPinnedObject(), out bitmap), "CreateBitmapFromMemory");
                Check(f.CreateBitmapScaler(out scaler), "CreateBitmapScaler");
                bool shrinking = place.Width < sw || place.Height < sh;
                Check(scaler.Initialize(bitmap, place.Width, place.Height, shrinking ? Fant : Linear), "Initialize");
                // Only the visible part of the scaled picture is computed (fill crops).
                rect = Marshal.AllocHGlobal(16);
                Marshal.WriteInt32(rect, 0, vis.Left - place.Left);
                Marshal.WriteInt32(rect, 4, vis.Top - place.Top);
                Marshal.WriteInt32(rect, 8, vis.Width);
                Marshal.WriteInt32(rect, 12, vis.Height);
                Check(scaler.CopyPixels(rect, dstStride, dstStride * (vis.Height - 1) + vis.Width * 4, to), "CopyPixels");
                return true;
            }
            catch (Exception e)
            {
                if (Interlocked.Exchange(ref warned, 1) == 0) Log.Error("Backgrounds: scaling with WIC; GDI scales instead", e);
                return false;
            }
            finally
            {
                if (rect != IntPtr.Zero) Marshal.FreeHGlobal(rect);
                if (scaler != null) Marshal.ReleaseComObject(scaler);
                if (bitmap != null) Marshal.ReleaseComObject(bitmap);
                pin.Free();
            }
        }

        // The same into a managed dw x dh picture.
        public static bool Scale(int[] src, int sw, int sh, int[] dst, int dw, int dh, RECT place)
        {
            if (dst == null || dw <= 0 || dh <= 0 || dst.Length < dw * dh) return false;
            var pin = GCHandle.Alloc(dst, GCHandleType.Pinned);
            try { return Scale(src, sw, sh, pin.AddrOfPinnedObject(), dw * 4, dw, dh, place); }
            finally { pin.Free(); }
        }

        static IWICImagingFactory Factory()
        {
            if (factory != null || unavailable) return factory;
            try { factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(FactoryClass, true)); }
            catch (Exception e)
            {
                unavailable = true;
                if (Interlocked.Exchange(ref warned, 1) == 0) Log.Error("Backgrounds: WIC is not available; GDI scales instead", e);
            }
            return factory;
        }

        // A thread that scaled lets its factory go before it ends.
        public static void ReleaseThread()
        {
            var f = factory;
            factory = null;
            unavailable = false;
            if (f == null) return;
            try { Marshal.FinalReleaseComObject(f); }
            catch (Exception) { }
        }

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new COMException("WIC " + what + " failed", hr);
        }
    }
}
