using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace QuickCapture
{
    internal static class GraphicsWindow
    {
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IItemFactory
        {
            IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        }

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
            IntPtr levels, uint levelCount, uint sdkVersion, out IntPtr device, IntPtr level, IntPtr context);
        [DllImport("d3d11.dll")]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);

        private static IDirect3DDevice NewDevice()
        {
            IntPtr d3d = IntPtr.Zero, dxgi = IntPtr.Zero, device = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 32, IntPtr.Zero, 0, 7,
                    out d3d, IntPtr.Zero, IntPtr.Zero));
                var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, ref iid, out dxgi));
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out device));
                return (IDirect3DDevice)Marshal.GetObjectForIUnknown(device);
            }
            finally
            {
                if (device != IntPtr.Zero) Marshal.Release(device);
                if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
                if (d3d != IntPtr.Zero) Marshal.Release(d3d);
            }
        }

        internal static Bitmap Take(IntPtr target)
        {
            return Take(target,null);
        }

        internal static Bitmap Take(IntPtr target, Action authorize)
        {
            if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Windows Graphics Capture is unavailable.");
            var factory = (IItemFactory)WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
            var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            IntPtr raw = factory.CreateForWindow(target, ref iid);
            GraphicsCaptureItem item;
            try { item = (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(raw); }
            finally { Marshal.Release(raw); }
            var size = item.Size;
            if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 32 * 1024 * 1024)
                throw new InvalidOperationException("Unsupported capture size.");
            using (var device = NewDevice())
            using (var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size))
            using (var session = pool.CreateCaptureSession(item))
            {
                session.IsCursorCaptureEnabled = false;
                if (authorize!=null) authorize();
                session.StartCapture();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 2500)
                {
                    using (var frame = pool.TryGetNextFrame())
                    {
                        if (frame == null) { Thread.Sleep(16); continue; }
                        if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
                            throw new InvalidOperationException("Window resized during capture. Try again.");
                        using (var bmp = SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask().GetAwaiter().GetResult())
                        {
                            var data = new byte[checked(bmp.PixelWidth * bmp.PixelHeight * 4)];
                            bmp.CopyToBuffer(data.AsBuffer());
                            var image = new Bitmap(bmp.PixelWidth, bmp.PixelHeight, PixelFormat.Format32bppRgb);
                            try
                            {
                                var rect = new Rectangle(0, 0, image.Width, image.Height);
                                var pixels = image.LockBits(rect, ImageLockMode.WriteOnly, image.PixelFormat);
                                try { Marshal.Copy(data, 0, pixels.Scan0, data.Length); }
                                finally { image.UnlockBits(pixels); }
                                return image;
                            }
                            catch { image.Dispose(); throw; }
                        }
                    }
                }
                throw new TimeoutException("No window frame was received.");
            }
        }
    }
}
