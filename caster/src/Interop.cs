using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Caster
{
    // The COM plumbing, without a Windows projection package and without unsafe code: every method is called through
    // a delegate made from the object's table of functions (slot numbers checked against the Windows 10.0.26100 headers:
    // d3d11.h, dxgi.h, dxgi1_2.h, d3d11_4.h, windows.graphics.capture.h, windows.graphics.capture.interop.h,
    // windows.graphics.directx.direct3d11.interop.h). The delegates are made once per function and kept.
    internal static class Com
    {
        static readonly Dictionary<long, Delegate> made = new Dictionary<long, Delegate>();
        static readonly Dictionary<Type, int> kinds = new Dictionary<Type, int>();

        public static T Fn<T>(IntPtr obj, int slot) where T : class
        {
            if (obj == IntPtr.Zero) throw new InvalidOperationException("a call on nothing (" + typeof(T).Name + ")");
            IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
            lock (made)
            {
                int kind;
                if (!kinds.TryGetValue(typeof(T), out kind)) { kind = kinds.Count + 1; kinds[typeof(T)] = kind; }
                long key = fn.ToInt64() ^ ((long)kind << 56);
                Delegate d;
                if (!made.TryGetValue(key, out d)) { d = Marshal.GetDelegateForFunctionPointer(fn, typeof(T)); made[key] = d; }
                return (T)(object)d;
            }
        }

        public static IntPtr QI(IntPtr obj, Guid iid)
        {
            if (obj == IntPtr.Zero) return IntPtr.Zero;
            IntPtr r;
            return Fn<D.GuidOut>(obj, 0)(obj, ref iid, out r) == 0 ? r : IntPtr.Zero;
        }

        public static void Release(ref IntPtr p)
        {
            IntPtr q = p;
            p = IntPtr.Zero;
            if (q != IntPtr.Zero) { try { Marshal.Release(q); } catch { } }
        }

        public static void Check(int hr, string what)
        {
            if (hr < 0) throw new ComFail(hr, what);
        }

        // ---- WinRT bits from combase.dll

        [DllImport("combase.dll")] static extern int RoInitialize(int type);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr cls, ref Guid iid, out IntPtr factory);
        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int len, out IntPtr hs);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr hs);

        public static void Mta() { try { RoInitialize(1); } catch { } }

        public static IntPtr Factory(string cls, Guid iid)
        {
            IntPtr hs;
            Check(WindowsCreateString(cls, cls.Length, out hs), "name " + cls);
            try
            {
                IntPtr f;
                Check(RoGetActivationFactory(hs, ref iid, out f), "factory " + cls);
                return f;
            }
            finally { WindowsDeleteString(hs); }
        }
    }

    internal sealed class ComFail : Exception
    {
        public readonly int Hr;
        public ComFail(int hr, string what) : base(what + " failed (0x" + hr.ToString("X8") + ")") { Hr = hr; }
    }

    internal static class Iid
    {
        public static readonly Guid Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        public static readonly Guid DxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        public static readonly Guid DxgiFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
        public static readonly Guid Multithread = new Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0");
        public static readonly Guid Direct3DDevice = new Guid("a37624ab-8d5f-4650-9d3e-9eae3d9bc670");
        public static readonly Guid DxgiAccess = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        public static readonly Guid ItemInterop = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        public static readonly Guid Item = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        public static readonly Guid PoolStatics2 = new Guid("589b103f-6bbc-5df5-a991-02e28b3b66d5");
        public static readonly Guid Pool = new Guid("24eb6d22-1975-422e-82e7-780dbd8ddf24");
        public static readonly Guid Frame = new Guid("fa50c623-38da-4b32-acf3-fa9734ad800e");
        public static readonly Guid Session = new Guid("814e42a9-f70f-4ad7-939b-fddcc6eb880d");
        public static readonly Guid Session2 = new Guid("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
        public static readonly Guid Session3 = new Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be");
        public static readonly Guid Session5 = new Guid("67c0ea62-1f85-5061-925a-239be0ac09cb");
        public static readonly Guid Closable = new Guid("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
    }

    // TypedEventHandler<GraphicsCaptureItem, Object> (its id from windows.graphics.capture.h): Windows calls Invoke when
    // it closes a capture item by itself (the screen went away, its graphics card reset...)
    [ComImport, ComVisible(true), Guid("e9c610c0-a68c-5bd9-8021-8589346eeee2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IItemClosed
    {
        [PreserveSig] int Invoke(IntPtr sender, IntPtr args);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class ItemClosed : IItemClosed
    {
        public volatile bool Fired;
        public int Invoke(IntPtr sender, IntPtr args) { Fired = true; return 0; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SizeInt32 { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TexDesc
    {
        public uint Width, Height, MipLevels, ArraySize;
        public int Format;
        public uint SampleCount, SampleQuality;
        public int Usage;
        public uint BindFlags, CpuAccess, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Box { public uint Left, Top, Front, Right, Bottom, Back; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SwapDesc1
    {
        public uint Width, Height;
        public int Format, Stereo;
        public uint SampleCount, SampleQuality, BufferUsage, BufferCount;
        public int Scaling, SwapEffect, AlphaMode;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Mapped { public IntPtr Data; public uint RowPitch, DepthPitch; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct InitData { public IntPtr Mem; public uint Pitch, SlicePitch; }

    // the shapes of the functions called (first argument = the object itself)
    internal static class D
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Hr(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void V(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GuidOut(IntPtr self, ref Guid iid, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Out(IntPtr self, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void VOut(IntPtr self, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int PtrOut(IntPtr self, IntPtr a, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int PtrPtrOut(IntPtr self, IntPtr a, IntPtr b, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int PtrGuidOut(IntPtr self, IntPtr a, ref Guid iid, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int UIntGuidOut(IntPtr self, uint n, ref Guid iid, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int PoolMake(IntPtr self, IntPtr device, int format, int buffers, SizeInt32 size, out IntPtr pool);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int PoolRecreate(IntPtr self, IntPtr device, int format, int buffers, SizeInt32 size);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Size(IntPtr self, out SizeInt32 s);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Byte(IntPtr self, byte v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Long(IntPtr self, long v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Int(IntPtr self, int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int MakeTex(IntPtr self, ref TexDesc d, IntPtr init, out IntPtr tex);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void VPtrPtr(IntPtr self, IntPtr a, IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void VPtr(IntPtr self, IntPtr a);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void CopyRegion(IntPtr self, IntPtr dst, uint dstSub, uint x, uint y, uint z, IntPtr src, uint srcSub, ref Box box);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Map(IntPtr self, IntPtr res, uint sub, int type, uint flags, out Mapped m);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Unmap(IntPtr self, IntPtr res, uint sub);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Desc(IntPtr self, out TexDesc d);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int MakeSwap(IntPtr self, IntPtr device, IntPtr hwnd, ref SwapDesc1 d, IntPtr full, IntPtr output, out IntPtr swap);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Present(IntPtr self, uint sync, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Resize(IntPtr self, uint count, uint w, uint h, int format, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int BoolSet(IntPtr self, int on);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int AddEvent(IntPtr self, IntPtr handler, out long token);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Invoke2(IntPtr self, IntPtr a, IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int OutLong(IntPtr self, out long v);
    }

    // One Direct3D 11 device of our own, and the few things done with it. Used by ONE thread only (the picture thread);
    // Windows' capture works on it from its own threads too, so the device is told to guard itself.
    internal sealed class Gpu : IDisposable
    {
        public IntPtr Device, Context, Rt, Factory;     // Rt = the same device as Windows.Graphics.Capture wants it
        public const int Bgra = 87;                     // DXGI_FORMAT_B8G8R8A8_UNORM = DirectXPixelFormat B8G8R8A8UIntNormalized

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, int[] levels, uint n, uint sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("d3d11.dll")]
        static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr inspectable);

        public static Gpu Make()
        {
            var g = new Gpu();
            try
            {
                int level;
                int[] levels = { 0xb100, 0xb000, 0xa100, 0xa000 };
                Com.Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, levels, (uint)levels.Length, 7, out g.Device, out level, out g.Context), "the graphics device");
                IntPtr mt = Com.QI(g.Device, Iid.Multithread);
                if (mt != IntPtr.Zero) { Com.Fn<D.BoolSet>(mt, 5)(mt, 1); Com.Release(ref mt); }
                IntPtr dxgi = Com.QI(g.Device, Iid.DxgiDevice), adapter = IntPtr.Zero, insp = IntPtr.Zero;
                try
                {
                    Com.Check(Com.Fn<D.Out>(dxgi, 7)(dxgi, out adapter), "the graphics card");                 // IDXGIDevice::GetAdapter
                    Guid f2 = Iid.DxgiFactory2;
                    Com.Check(Com.Fn<D.GuidOut>(adapter, 6)(adapter, ref f2, out g.Factory), "DXGI factory");  // IDXGIObject::GetParent
                    Com.Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out insp), "the WinRT device");
                    g.Rt = Com.QI(insp, Iid.Direct3DDevice);
                    if (g.Rt == IntPtr.Zero) throw new ComFail(-1, "IDirect3DDevice");
                }
                finally { Com.Release(ref insp); Com.Release(ref adapter); Com.Release(ref dxgi); }
                return g;
            }
            catch { g.Dispose(); throw; }
        }

        // 0 = fine; otherwise the reason the device is gone
        public int Removed() { return Device == IntPtr.Zero ? -1 : Com.Fn<D.Hr>(Device, 39)(Device); }

        public IntPtr Texture(int w, int h, int mips, uint bind, uint misc, int usage = 0, uint cpu = 0, byte[] pixels = null)
        {
            var d = new TexDesc { Width = (uint)w, Height = (uint)h, MipLevels = (uint)mips, ArraySize = 1, Format = Bgra, SampleCount = 1, Usage = usage, BindFlags = bind, CpuAccess = cpu, MiscFlags = misc };
            IntPtr tex;
            if (pixels == null)
            {
                Com.Check(Com.Fn<D.MakeTex>(Device, 5)(Device, ref d, IntPtr.Zero, out tex), "a picture " + w + "x" + h);
                return tex;
            }
            GCHandle pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            IntPtr init = Marshal.AllocHGlobal(Marshal.SizeOf<InitData>());
            try
            {
                Marshal.StructureToPtr(new InitData { Mem = pin.AddrOfPinnedObject(), Pitch = (uint)(w * 4), SlicePitch = (uint)(w * h * 4) }, init, false);
                Com.Check(Com.Fn<D.MakeTex>(Device, 5)(Device, ref d, init, out tex), "a picture " + w + "x" + h);
                return tex;
            }
            finally { Marshal.FreeHGlobal(init); pin.Free(); }
        }

        // a plain picture of one colour (bgra)
        public IntPtr Solid(int w, int h, byte b, byte g, byte r)
        {
            var px = new byte[w * h * 4];
            for (int i = 0; i < px.Length; i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255; }
            return Texture(w, h, 1, 0x8, 0, 0, 0, px);
        }

        public IntPtr View(IntPtr tex)
        {
            IntPtr v;
            Com.Check(Com.Fn<D.PtrPtrOut>(Device, 7)(Device, tex, IntPtr.Zero, out v), "a view");
            return v;
        }

        public void CopyAll(IntPtr dst, IntPtr src) { Com.Fn<D.VPtrPtr>(Context, 47)(Context, dst, src); }

        public void Copy(IntPtr dst, uint dstSub, int x, int y, IntPtr src, uint srcSub, int sx, int sy, int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            var b = new Box { Left = (uint)sx, Top = (uint)sy, Front = 0, Right = (uint)(sx + w), Bottom = (uint)(sy + h), Back = 1 };
            Com.Fn<D.CopyRegion>(Context, 46)(Context, dst, dstSub, (uint)x, (uint)y, 0, src, srcSub, ref b);
        }

        public void Mips(IntPtr view) { Com.Fn<D.VPtr>(Context, 54)(Context, view); }
        public void Flush() { if (Context != IntPtr.Zero) Com.Fn<D.V>(Context, 111)(Context); }

        public static TexDesc DescOf(IntPtr tex) { TexDesc d; Com.Fn<D.Desc>(tex, 10)(tex, out d); return d; }

        public IntPtr SwapChain(IntPtr hwnd, int w, int h)
        {
            var d = new SwapDesc1 { Width = (uint)w, Height = (uint)h, Format = Bgra, SampleCount = 1, BufferUsage = 0x20, BufferCount = 2, Scaling = 0, SwapEffect = 4, AlphaMode = 3 };
            IntPtr s;
            int hr = Com.Fn<D.MakeSwap>(Factory, 15)(Factory, Device, hwnd, ref d, IntPtr.Zero, IntPtr.Zero, out s);
            if (hr < 0)
            {
                d.SwapEffect = 3;       // flip sequential, for an older Windows
                hr = Com.Fn<D.MakeSwap>(Factory, 15)(Factory, Device, hwnd, ref d, IntPtr.Zero, IntPtr.Zero, out s);
            }
            Com.Check(hr, "a picture for a tile");
            return s;
        }

        public static IntPtr BackBuffer(IntPtr swap)
        {
            Guid t = Iid.Texture2D;
            IntPtr b;
            Com.Check(Com.Fn<D.UIntGuidOut>(swap, 9)(swap, 0, ref t, out b), "the tile's picture");
            return b;
        }

        // sync interval 0 (never waits for any screen's refresh) and DXGI_PRESENT_DO_NOT_WAIT: if the window's queue is full
        // the call returns at once (DXGI_ERROR_WAS_STILL_DRAWING) instead of holding up every other tile
        public static int Present(IntPtr swap) { return Com.Fn<D.Present>(swap, 8)(swap, 0, 0x8); }
        public const int StillDrawing = unchecked((int)0x887A000A);
        public static int Resize(IntPtr swap, int w, int h) { return Com.Fn<D.Resize>(swap, 13)(swap, 0, (uint)w, (uint)h, 0, 0); }

        // a few pixels of a picture, read back into memory only (tests: "is it not all black?"). Never written anywhere.
        public byte[] Sample(IntPtr tex, int w, int h, int grid)
        {
            IntPtr st = Texture(w, h, 1, 0, 0, 3, 0x20000);
            try
            {
                Copy(st, 0, 0, 0, tex, 0, 0, 0, w, h);
                Mapped m;
                Com.Check(Com.Fn<D.Map>(Context, 14)(Context, st, 0, 1, 0, out m), "reading a picture back");
                var px = new byte[grid * grid * 4];
                try
                {
                    for (int gy = 0; gy < grid; gy++)
                        for (int gx = 0; gx < grid; gx++)
                        {
                            int x = (int)((gx + 0.5) * w / grid), y = (int)((gy + 0.5) * h / grid);
                            int v = Marshal.ReadInt32(m.Data, (int)(y * m.RowPitch) + x * 4);
                            Array.Copy(BitConverter.GetBytes(v), 0, px, (gy * grid + gx) * 4, 4);
                        }
                }
                finally { Com.Fn<D.Unmap>(Context, 15)(Context, st, 0); }
                return px;
            }
            finally { Com.Release(ref st); }
        }

        // a whole picture read back into memory (tests only; never written anywhere unless it holds only test colours)
        public byte[] ReadAll(IntPtr tex, int w, int h)
        {
            IntPtr st = Texture(w, h, 1, 0, 0, 3, 0x20000);
            try
            {
                Copy(st, 0, 0, 0, tex, 0, 0, 0, w, h);
                Mapped m;
                Com.Check(Com.Fn<D.Map>(Context, 14)(Context, st, 0, 1, 0, out m), "reading a picture back");
                var px = new byte[w * h * 4];
                try { for (int y = 0; y < h; y++) Marshal.Copy(m.Data + (int)(y * m.RowPitch), px, y * w * 4, w * 4); }
                finally { Com.Fn<D.Unmap>(Context, 15)(Context, st, 0); }
                return px;
            }
            finally { Com.Release(ref st); }
        }

        // one pixel (bgra as an int) of a picture
        public int Pixel(IntPtr tex, int x, int y)
        {
            IntPtr st = Texture(1, 1, 1, 0, 0, 3, 0x20000);
            try
            {
                Copy(st, 0, 0, 0, tex, 0, x, y, 1, 1);
                Mapped m;
                Com.Check(Com.Fn<D.Map>(Context, 14)(Context, st, 0, 1, 0, out m), "reading a pixel back");
                try { return Marshal.ReadInt32(m.Data) & 0xFFFFFF; }
                finally { Com.Fn<D.Unmap>(Context, 15)(Context, st, 0); }
            }
            finally { Com.Release(ref st); }
        }

        public void Dispose()
        {
            try { if (Context != IntPtr.Zero) { Com.Fn<D.V>(Context, 110)(Context); Flush(); } } catch { }
            Com.Release(ref Rt);
            Com.Release(ref Factory);
            Com.Release(ref Context);
            Com.Release(ref Device);
        }
    }
}
