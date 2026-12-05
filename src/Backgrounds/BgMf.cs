// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Runtime.InteropServices;

namespace Vaela.Backgrounds
{
    // Media Foundation through COM interop: a Source Reader that decodes a video file into RGB32
    // frames, scaled by Media Foundation's video processor to the size the host needs. Used on one
    // MTA thread per playing video (BgVideo). Windows N editions without Media Foundation fail in
    // Startup (DllNotFoundException), which callers treat as "videos unavailable".
    //
    // Why not WPF's MediaElement: on Windows 11 24H2 and later the desktop (Progman) has no
    // redirection bitmap, and DWM only composes child windows there that draw through GDI into
    // layered windows; WPF content in any render mode stays invisible (checked on this PC, build
    // 26300, and reported by other wallpaper engines). So the hosts paint frames with GDI.
    // (Decoding on the graphics card was tried too: reading each frame back made it slower.)
    internal static class BgMf
    {
        public const int MF_VERSION = 0x00020070;
        public const int MFSTARTUP_LITE = 1;
        public const int FIRST_VIDEO_STREAM = unchecked((int)0xFFFFFFFC);
        public const int ALL_STREAMS = unchecked((int)0xFFFFFFFE);
        public const int MEDIASOURCE = unchecked((int)0xFFFFFFFF);
        public const int READERF_ERROR = 0x1, READERF_ENDOFSTREAM = 0x2, READERF_CURRENTMEDIATYPECHANGED = 0x20, READERF_STREAMTICK = 0x100;
        public const short VT_I8 = 20, VT_UI8 = 21;

        public static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        public static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        public static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        public static readonly Guid MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING = new Guid("0f81da2c-b537-4672-a8b2-a681b17307a3");
        public static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");
        public static readonly Guid MF_PD_DURATION = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

        [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFShutdown();
        [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFCreateAttributes(out IMFAttributes attributes, int initialSize);
        [DllImport("mfplat.dll", ExactSpelling = true)] public static extern int MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfreadwrite.dll", ExactSpelling = true)]
        public static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IMFAttributes attributes, out IMFSourceReader reader);
        [DllImport("ole32.dll")] public static extern int PropVariantClear(IntPtr pvar);

        static int started;
        static readonly object gate = new object();

        // Process-wide, reference counted. Throws when Media Foundation is missing.
        public static void Startup()
        {
            lock (gate)
            {
                if (started > 0) { started++; return; }
                int hr = MFStartup(MF_VERSION, MFSTARTUP_LITE);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                started = 1;
            }
        }

        public static void Shutdown()
        {
            lock (gate)
            {
                if (started == 0 || --started > 0) return;
                try { MFShutdown(); } catch { }
            }
        }

        public static void Check(int hr, string what)
        {
            if (hr < 0) throw new COMException(what + " failed (0x" + hr.ToString("X8") + ")", hr);
        }

        public static void Release(object o)
        {
            if (o != null && Marshal.IsComObject(o)) { try { Marshal.ReleaseComObject(o); } catch { } }
        }

        public static long Pack(int hi, int lo) { return ((long)(uint)hi << 32) | (uint)lo; }
        public static int Hi(long v) { return (int)(v >> 32); }
        public static int Lo(long v) { return (int)(v & 0xFFFFFFFF); }
    }

    // ---- COM interfaces (vtable order matters; derived interfaces repeat IMFAttributes) ----------

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFAttributes
    {
        [PreserveSig] int GetItem([In] ref Guid key, IntPtr value);
        [PreserveSig] int GetItemType([In] ref Guid key, out int type);
        [PreserveSig] int CompareItem([In] ref Guid key, IntPtr value, out int result);
        [PreserveSig] int Compare(IMFAttributes theirs, int matchType, out int result);
        [PreserveSig] int GetUINT32([In] ref Guid key, out int value);
        [PreserveSig] int GetUINT64([In] ref Guid key, out long value);
        [PreserveSig] int GetDouble([In] ref Guid key, out double value);
        [PreserveSig] int GetGUID([In] ref Guid key, out Guid value);
        [PreserveSig] int GetStringLength([In] ref Guid key, out int length);
        [PreserveSig] int GetString([In] ref Guid key, IntPtr buffer, int size, IntPtr length);
        [PreserveSig] int GetAllocatedString([In] ref Guid key, out IntPtr value, out int length);
        [PreserveSig] int GetBlobSize([In] ref Guid key, out int size);
        [PreserveSig] int GetBlob([In] ref Guid key, IntPtr buffer, int size, IntPtr written);
        [PreserveSig] int GetAllocatedBlob([In] ref Guid key, out IntPtr buffer, out int size);
        [PreserveSig] int GetUnknown([In] ref Guid key, [In] ref Guid riid, out IntPtr value);
        [PreserveSig] int SetItem([In] ref Guid key, IntPtr value);
        [PreserveSig] int DeleteItem([In] ref Guid key);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] ref Guid key, int value);
        [PreserveSig] int SetUINT64([In] ref Guid key, long value);
        [PreserveSig] int SetDouble([In] ref Guid key, double value);
        [PreserveSig] int SetGUID([In] ref Guid key, [In] ref Guid value);
        [PreserveSig] int SetString([In] ref Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int SetBlob([In] ref Guid key, IntPtr buffer, int size);
        [PreserveSig] int SetUnknown([In] ref Guid key, IntPtr unknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetItemByIndex(int index, out Guid key, IntPtr value);
        [PreserveSig] int CopyAllItems(IMFAttributes destination);
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaType
    {
        [PreserveSig] int GetItem([In] ref Guid key, IntPtr value);
        [PreserveSig] int GetItemType([In] ref Guid key, out int type);
        [PreserveSig] int CompareItem([In] ref Guid key, IntPtr value, out int result);
        [PreserveSig] int Compare(IMFAttributes theirs, int matchType, out int result);
        [PreserveSig] int GetUINT32([In] ref Guid key, out int value);
        [PreserveSig] int GetUINT64([In] ref Guid key, out long value);
        [PreserveSig] int GetDouble([In] ref Guid key, out double value);
        [PreserveSig] int GetGUID([In] ref Guid key, out Guid value);
        [PreserveSig] int GetStringLength([In] ref Guid key, out int length);
        [PreserveSig] int GetString([In] ref Guid key, IntPtr buffer, int size, IntPtr length);
        [PreserveSig] int GetAllocatedString([In] ref Guid key, out IntPtr value, out int length);
        [PreserveSig] int GetBlobSize([In] ref Guid key, out int size);
        [PreserveSig] int GetBlob([In] ref Guid key, IntPtr buffer, int size, IntPtr written);
        [PreserveSig] int GetAllocatedBlob([In] ref Guid key, out IntPtr buffer, out int size);
        [PreserveSig] int GetUnknown([In] ref Guid key, [In] ref Guid riid, out IntPtr value);
        [PreserveSig] int SetItem([In] ref Guid key, IntPtr value);
        [PreserveSig] int DeleteItem([In] ref Guid key);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] ref Guid key, int value);
        [PreserveSig] int SetUINT64([In] ref Guid key, long value);
        [PreserveSig] int SetDouble([In] ref Guid key, double value);
        [PreserveSig] int SetGUID([In] ref Guid key, [In] ref Guid value);
        [PreserveSig] int SetString([In] ref Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int SetBlob([In] ref Guid key, IntPtr buffer, int size);
        [PreserveSig] int SetUnknown([In] ref Guid key, IntPtr unknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetItemByIndex(int index, out Guid key, IntPtr value);
        [PreserveSig] int CopyAllItems(IMFAttributes destination);
        // IMFMediaType
        [PreserveSig] int GetMajorType(out Guid major);
        [PreserveSig] int IsCompressedFormat(out int compressed);
        [PreserveSig] int IsEqual(IMFMediaType other, out int flags);
        [PreserveSig] int GetRepresentation(Guid representation, out IntPtr value);
        [PreserveSig] int FreeRepresentation(Guid representation, IntPtr value);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSample
    {
        [PreserveSig] int GetItem([In] ref Guid key, IntPtr value);
        [PreserveSig] int GetItemType([In] ref Guid key, out int type);
        [PreserveSig] int CompareItem([In] ref Guid key, IntPtr value, out int result);
        [PreserveSig] int Compare(IMFAttributes theirs, int matchType, out int result);
        [PreserveSig] int GetUINT32([In] ref Guid key, out int value);
        [PreserveSig] int GetUINT64([In] ref Guid key, out long value);
        [PreserveSig] int GetDouble([In] ref Guid key, out double value);
        [PreserveSig] int GetGUID([In] ref Guid key, out Guid value);
        [PreserveSig] int GetStringLength([In] ref Guid key, out int length);
        [PreserveSig] int GetString([In] ref Guid key, IntPtr buffer, int size, IntPtr length);
        [PreserveSig] int GetAllocatedString([In] ref Guid key, out IntPtr value, out int length);
        [PreserveSig] int GetBlobSize([In] ref Guid key, out int size);
        [PreserveSig] int GetBlob([In] ref Guid key, IntPtr buffer, int size, IntPtr written);
        [PreserveSig] int GetAllocatedBlob([In] ref Guid key, out IntPtr buffer, out int size);
        [PreserveSig] int GetUnknown([In] ref Guid key, [In] ref Guid riid, out IntPtr value);
        [PreserveSig] int SetItem([In] ref Guid key, IntPtr value);
        [PreserveSig] int DeleteItem([In] ref Guid key);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] ref Guid key, int value);
        [PreserveSig] int SetUINT64([In] ref Guid key, long value);
        [PreserveSig] int SetDouble([In] ref Guid key, double value);
        [PreserveSig] int SetGUID([In] ref Guid key, [In] ref Guid value);
        [PreserveSig] int SetString([In] ref Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int SetBlob([In] ref Guid key, IntPtr buffer, int size);
        [PreserveSig] int SetUnknown([In] ref Guid key, IntPtr unknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetItemByIndex(int index, out Guid key, IntPtr value);
        [PreserveSig] int CopyAllItems(IMFAttributes destination);
        // IMFSample
        [PreserveSig] int GetSampleFlags(out int flags);
        [PreserveSig] int SetSampleFlags(int flags);
        [PreserveSig] int GetSampleTime(out long time);
        [PreserveSig] int SetSampleTime(long time);
        [PreserveSig] int GetSampleDuration(out long duration);
        [PreserveSig] int SetSampleDuration(long duration);
        [PreserveSig] int GetBufferCount(out int count);
        [PreserveSig] int GetBufferByIndex(int index, out IMFMediaBuffer buffer);
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
        [PreserveSig] int AddBuffer(IMFMediaBuffer buffer);
        [PreserveSig] int RemoveBufferByIndex(int index);
        [PreserveSig] int RemoveAllBuffers();
        [PreserveSig] int GetTotalLength(out int length);
        [PreserveSig] int CopyToBuffer(IMFMediaBuffer buffer);
    }

    [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
        [PreserveSig] int Unlock();
        [PreserveSig] int GetCurrentLength(out int length);
        [PreserveSig] int SetCurrentLength(int length);
        [PreserveSig] int GetMaxLength(out int length);
    }

    [ComImport, Guid("7DC9D5F9-9ED9-44ec-9BBF-0600BB589FBB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMF2DBuffer
    {
        [PreserveSig] int Lock2D(out IntPtr scanline0, out int pitch);
        [PreserveSig] int Unlock2D();
        [PreserveSig] int GetScanline0AndPitch(out IntPtr scanline0, out int pitch);
        [PreserveSig] int IsContiguousFormat(out int contiguous);
        [PreserveSig] int GetContiguousLength(out int length);
        [PreserveSig] int ContiguousCopyTo(IntPtr destination, int length);
        [PreserveSig] int ContiguousCopyFrom(IntPtr source, int length);
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(int stream, out int selected);
        [PreserveSig] int SetStreamSelection(int stream, int selected);
        [PreserveSig] int GetNativeMediaType(int stream, int index, out IMFMediaType type);
        [PreserveSig] int GetCurrentMediaType(int stream, out IMFMediaType type);
        [PreserveSig] int SetCurrentMediaType(int stream, IntPtr reserved, IMFMediaType type);
        [PreserveSig] int SetCurrentPosition([In] ref Guid timeFormat, IntPtr position);
        [PreserveSig] int ReadSample(int stream, int controlFlags, out int actualStream, out int streamFlags, out long timestamp, out IMFSample sample);
        [PreserveSig] int Flush(int stream);
        [PreserveSig] int GetServiceForStream(int stream, [In] ref Guid service, [In] ref Guid riid, out IntPtr value);
        [PreserveSig] int GetPresentationAttribute(int stream, [In] ref Guid attribute, IntPtr value);
    }

    // Receives a decoded frame while its buffer is locked: scan0 is the top row, pitch the distance
    // between rows in bytes (negative: the rows go upwards in memory).
    internal delegate void BgFrameHandler(long timestamp, IntPtr scan0, int pitch);

    // One open video file. Not thread-safe: use it from one (MTA) thread.
    internal sealed class BgVideoReader : IDisposable
    {
        IMFSourceReader reader;
        int codedWidth, codedHeight;
        public int SourceWidth { get; private set; }    // display size (pixel aspect ratio applied)
        public int SourceHeight { get; private set; }
        public int Width { get; private set; }          // the frames Read delivers
        public int Height { get; private set; }
        public int Stride { get; private set; }         // bytes per row as Media Foundation reports it (negative: bottom-up)
        public long DurationHns { get; private set; }   // 0 when unknown
        public bool Scaled { get; private set; }        // Media Foundation scales to the requested size
        public long LastFrameDurationHns { get; private set; }   // of the frame Read delivered last; 0 when unknown

        public BgVideoReader(string path)
        {
            IMFAttributes attrs = null;
            IMFMediaType native = null;
            try
            {
                BgMf.Check(BgMf.MFCreateAttributes(out attrs, 2), "MFCreateAttributes");
                var key = BgMf.MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING;
                attrs.SetUINT32(ref key, 1);
                key = BgMf.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS;
                attrs.SetUINT32(ref key, 1);
                IMFSourceReader r;
                BgMf.Check(BgMf.MFCreateSourceReaderFromURL(path, attrs, out r), "Opening the video");
                reader = r;
                reader.SetStreamSelection(BgMf.ALL_STREAMS, 0);
                BgMf.Check(reader.SetStreamSelection(BgMf.FIRST_VIDEO_STREAM, 1), "Selecting the video stream");
                BgMf.Check(reader.GetNativeMediaType(BgMf.FIRST_VIDEO_STREAM, 0, out native), "Reading the video format");
                long size;
                key = BgMf.MF_MT_FRAME_SIZE;
                BgMf.Check(native.GetUINT64(ref key, out size), "Reading the frame size");
                int w = BgMf.Hi(size), h = BgMf.Lo(size);
                codedWidth = w; codedHeight = h;
                long par;
                key = BgMf.MF_MT_PIXEL_ASPECT_RATIO;
                if (native.GetUINT64(ref key, out par) >= 0 && BgMf.Hi(par) > 0 && BgMf.Lo(par) > 0 && BgMf.Hi(par) != BgMf.Lo(par))
                    w = (int)Math.Round(w * (double)BgMf.Hi(par) / BgMf.Lo(par));
                if (w <= 0 || h <= 0) throw new InvalidOperationException("The video has no picture size");
                SourceWidth = w; SourceHeight = h;
                DurationHns = ReadDuration();
            }
            catch
            {
                BgMf.Release(native); BgMf.Release(attrs);
                Dispose();
                throw;
            }
            BgMf.Release(native); BgMf.Release(attrs);
        }

        long ReadDuration()
        {
            var pv = Marshal.AllocHGlobal(24);
            try
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0);
                var key = BgMf.MF_PD_DURATION;
                if (reader.GetPresentationAttribute(BgMf.MEDIASOURCE, ref key, pv) < 0) return 0;
                short vt = Marshal.ReadInt16(pv);
                long v = Marshal.ReadInt64(pv, 8);
                BgMf.PropVariantClear(pv);
                return (vt == BgMf.VT_UI8 || vt == BgMf.VT_I8) && v > 0 ? v : 0;
            }
            finally { Marshal.FreeHGlobal(pv); }
        }

        // Asks for RGB32 frames of width x height (0 x 0: the video's own size). Media Foundation keeps
        // the picture's aspect ratio and letterboxes inside that size; with stretch the output pixels
        // are declared non-square so that the picture fills it (shown with square pixels: stretched).
        // Returns false when Media Foundation would not scale; frames then come at the video's own size.
        public bool Configure(int width, int height, bool stretch)
        {
            bool wantScale = width > 0 && height > 0;
            if (wantScale)
            {
                int w = Math.Max(2, width & ~1), h = Math.Max(2, height & ~1);
                long parN = 1, parD = 1;
                if (stretch)
                {
                    // display aspect of the output = w * parN / (h * parD) must equal SourceWidth / SourceHeight
                    parN = (long)SourceWidth * h; parD = (long)SourceHeight * w;
                    long g = Gcd(parN, parD);
                    parN /= g; parD /= g;
                    while (parN > int.MaxValue || parD > int.MaxValue) { parN = (parN + 1) / 2; parD = (parD + 1) / 2; }
                    if (parN < 1) parN = 1;
                    if (parD < 1) parD = 1;
                }
                if (TrySetTypeHr(w, h, (int)parN, (int)parD) >= 0) { Scaled = true; ReadBack(); return true; }
            }
            Scaled = false;
            if (TrySetTypeHr(codedWidth, codedHeight, 1, 1) < 0) BgMf.Check(TrySetTypeHr(0, 0, 1, 1), "Choosing RGB32 output");
            ReadBack();
            return !wantScale;
        }

        static long Gcd(long a, long b)
        {
            while (b != 0) { long t = a % b; a = b; b = t; }
            return a == 0 ? 1 : a;
        }

        int TrySetTypeHr(int w, int h, int parN, int parD)
        {
            IMFMediaType type = null;
            try
            {
                int hr = BgMf.MFCreateMediaType(out type);
                if (hr < 0) return hr;
                var key = BgMf.MF_MT_MAJOR_TYPE; var value = BgMf.MFMediaType_Video;
                type.SetGUID(ref key, ref value);
                key = BgMf.MF_MT_SUBTYPE; value = BgMf.MFVideoFormat_RGB32;
                type.SetGUID(ref key, ref value);
                if (w > 0 && h > 0)
                {
                    key = BgMf.MF_MT_FRAME_SIZE;
                    type.SetUINT64(ref key, BgMf.Pack(w, h));
                    key = BgMf.MF_MT_PIXEL_ASPECT_RATIO;
                    type.SetUINT64(ref key, BgMf.Pack(parN, parD));
                }
                return reader.SetCurrentMediaType(BgMf.FIRST_VIDEO_STREAM, IntPtr.Zero, type);
            }
            finally { BgMf.Release(type); }
        }

        void ReadBack()
        {
            IMFMediaType cur = null;
            try
            {
                BgMf.Check(reader.GetCurrentMediaType(BgMf.FIRST_VIDEO_STREAM, out cur), "Reading the output format");
                long size;
                var key = BgMf.MF_MT_FRAME_SIZE;
                BgMf.Check(cur.GetUINT64(ref key, out size), "Reading the output size");
                Width = BgMf.Hi(size); Height = BgMf.Lo(size);
                int stride;
                key = BgMf.MF_MT_DEFAULT_STRIDE;
                Stride = cur.GetUINT32(ref key, out stride) >= 0 && stride != 0 ? stride : Width * 4;
            }
            finally { BgMf.Release(cur); }
        }

        // Seeks to the key frame at or before hns; frames before hns still come (callers skip them).
        public void Seek(long hns)
        {
            var pv = Marshal.AllocHGlobal(24);
            try
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0);
                Marshal.WriteInt16(pv, BgMf.VT_I8);
                Marshal.WriteInt64(pv, 8, Math.Max(0, hns));
                var format = Guid.Empty;
                BgMf.Check(reader.SetCurrentPosition(ref format, pv), "Seeking");
            }
            finally { Marshal.FreeHGlobal(pv); }
        }

        // Reads the next frame and hands it to consume while it is locked. Returns false at the end
        // of the stream (Seek(0) starts over).
        public bool Read(out long timestamp, BgFrameHandler consume)
        {
            timestamp = 0;
            for (int guard = 0; guard < 64; guard++)
            {
                int actual, flags; long ts; IMFSample sample;
                BgMf.Check(reader.ReadSample(BgMf.FIRST_VIDEO_STREAM, 0, out actual, out flags, out ts, out sample), "Decoding");
                try
                {
                    if ((flags & BgMf.READERF_ERROR) != 0) throw new COMException("The video could not be decoded");
                    if ((flags & BgMf.READERF_CURRENTMEDIATYPECHANGED) != 0) ReadBack();
                    if ((flags & BgMf.READERF_ENDOFSTREAM) != 0) return false;
                    if (sample == null) continue; // a stream tick or a gap
                    timestamp = ts;
                    long d;
                    LastFrameDurationHns = sample.GetSampleDuration(out d) >= 0 && d > 0 ? d : 0;
                    if (consume != null) Deliver(ts, sample, consume);
                    return true;
                }
                finally { BgMf.Release(sample); }
            }
            return false;
        }

        void Deliver(long ts, IMFSample sample, BgFrameHandler consume)
        {
            IMFMediaBuffer buffer = null;
            try
            {
                BgMf.Check(sample.ConvertToContiguousBuffer(out buffer), "Reading a frame");
                var twoD = buffer as IMF2DBuffer;
                IntPtr scan0; int pitch;
                if (twoD != null && twoD.Lock2D(out scan0, out pitch) >= 0)
                {
                    try { consume(ts, scan0, pitch); }
                    finally { twoD.Unlock2D(); }
                    return;
                }
                IntPtr data; int max, cur;
                BgMf.Check(buffer.Lock(out data, out max, out cur), "Locking a frame");
                try
                {
                    int stride = Stride;
                    if (stride < 0) consume(ts, BgNative.Offset(data, (long)(Height - 1) * -stride), stride);
                    else consume(ts, data, stride);
                }
                finally { buffer.Unlock(); }
            }
            finally { BgMf.Release(buffer); }
        }

        public void Dispose()
        {
            var r = reader;
            reader = null;
            BgMf.Release(r);
        }
    }
}
