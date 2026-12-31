using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PadLinkHost
{
    public class MonitorDescriptor
    {
        public int Index;
        public string Name;
        public int Width;
        public int Height;
        public bool Primary;
    }

    public class ScreenStreamer : IDisposable
    {
        private readonly ImageCodecInfo _jpegCodec;
        private Bitmap _srcBmp;
        private Bitmap _dstBmp;
        private int _srcW;
        private int _srcH;
        private int _dstW;
        private int _dstH;
        private readonly MemoryStream _jpegStream = new MemoryStream(128 * 1024);
        private ulong _lastHash;
        private int _lastMonitorIdx = -1;
        private int _lastQuality = -1;
        private int _lastMaxW = -1;
        private uint _frameSeq;
        private long _lastForcedSendTicks;
        private const int SRCCOPY = 0x00CC0020;
        private const int CAPTUREBLT = 0x40000000;

        public ScreenStreamer()
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < codecs.Length; i++)
            {
                if (codecs[i].FormatID == ImageFormat.Jpeg.Guid)
                {
                    _jpegCodec = codecs[i];
                    break;
                }
            }
        }

        public static List<MonitorDescriptor> GetMonitors()
        {
            List<MonitorDescriptor> list = new List<MonitorDescriptor>();
            Screen[] screens = Screen.AllScreens;
            if (screens == null || screens.Length == 0)
            {
                MonitorDescriptor fallback = new MonitorDescriptor();
                fallback.Index = 0;
                fallback.Name = "Display 1";
                fallback.Width = 1920;
                fallback.Height = 1080;
                fallback.Primary = true;
                list.Add(fallback);
                return list;
            }
            for (int i = 0; i < screens.Length; i++)
            {
                Screen s = screens[i];
                MonitorDescriptor m = new MonitorDescriptor();
                m.Index = i;
                m.Name = "显示器 " + (i + 1) + (s.Primary ? " (主屏)" : "");
                m.Width = s.Bounds.Width;
                m.Height = s.Bounds.Height;
                m.Primary = s.Primary;
                list.Add(m);
            }
            return list;
        }

        public static string BuildMonitorsJson(int activeMonitor)
        {
            List<MonitorDescriptor> list = GetMonitors();
            StringBuilder sb = new StringBuilder();
            sb.Append("[");
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(",");
                MonitorDescriptor m = list[i];
                sb.Append("{\"index\":").Append(m.Index);
                sb.Append(",\"name\":\"").Append(MiniJson.Escape(m.Name)).Append("\"");
                sb.Append(",\"width\":").Append(m.Width);
                sb.Append(",\"height\":").Append(m.Height);
                sb.Append(",\"primary\":").Append(m.Primary ? "true" : "false").Append("}");
            }
            sb.Append("]");
            return sb.ToString();
        }

        public byte[] CaptureFramePacket(int monitorIdx, int maxWidth, int quality, out uint frameSeqOut, out int widthOut, out int heightOut, out bool skipped)
        {
            skipped = false;
            frameSeqOut = _frameSeq;
            widthOut = 0;
            heightOut = 0;

            if (quality < 25) quality = 25;
            if (quality > 95) quality = 95;
            if (maxWidth < 480) maxWidth = 480;

            Rectangle bounds = InputInjector.GetMonitorBounds(monitorIdx);
            int srcW = Math.Max(1, bounds.Width);
            int srcH = Math.Max(1, bounds.Height);

            double scale = 1.0;
            if (srcW > maxWidth)
            {
                scale = maxWidth / (double)srcW;
            }
            int dstW = Math.Max(2, (int)Math.Round(srcW * scale));
            int dstH = Math.Max(2, (int)Math.Round(srcH * scale));
            if ((dstW & 1) != 0) dstW--;
            if ((dstH & 1) != 0) dstH--;

            EnsureBitmaps(srcW, srcH, dstW, dstH);

            bool capturedOk = false;
            IntPtr desktopDC = NativeInterop.GetDC(IntPtr.Zero);
            if (desktopDC != IntPtr.Zero)
            {
                try
                {
                    using (Graphics gSrc = Graphics.FromImage(_srcBmp))
                    {
                        IntPtr memDC = gSrc.GetHdc();
                        try
                        {
                            capturedOk = NativeInterop.BitBlt(memDC, 0, 0, srcW, srcH, desktopDC, bounds.Left, bounds.Top, SRCCOPY | CAPTUREBLT);
                            if (!capturedOk)
                            {
                                capturedOk = NativeInterop.BitBlt(memDC, 0, 0, srcW, srcH, desktopDC, bounds.Left, bounds.Top, SRCCOPY);
                            }
                        }
                        finally
                        {
                            gSrc.ReleaseHdc(memDC);
                        }
                    }
                }
                catch
                {
                    capturedOk = false;
                }
                finally
                {
                    NativeInterop.ReleaseDC(IntPtr.Zero, desktopDC);
                }
            }

            if (!capturedOk)
            {
                // Fallback placeholder frame when running in headless/non-interactive session
                using (Graphics g = Graphics.FromImage(_dstBmp))
                {
                    g.Clear(Color.FromArgb(15, 23, 42));
                    using (Font f = new Font("Segoe UI", 22, FontStyle.Bold))
                    using (Brush b = new SolidBrush(Color.FromArgb(148, 163, 184)))
                    {
                        g.DrawString("PadLink Desktop Stream Ready", f, b, 48, 48);
                    }
                }
            }
            else if (dstW == srcW && dstH == srcH)
            {
                using (Graphics gDst = Graphics.FromImage(_dstBmp))
                {
                    gDst.CompositingMode = CompositingMode.SourceCopy;
                    gDst.InterpolationMode = InterpolationMode.NearestNeighbor;
                    gDst.DrawImageUnscaled(_srcBmp, 0, 0);
                }
            }
            else
            {
                using (Graphics gDst = Graphics.FromImage(_dstBmp))
                {
                    gDst.CompositingMode = CompositingMode.SourceCopy;
                    gDst.InterpolationMode = InterpolationMode.Bilinear;
                    gDst.PixelOffsetMode = PixelOffsetMode.Half;
                    gDst.DrawImage(_srcBmp, new Rectangle(0, 0, dstW, dstH), new Rectangle(0, 0, srcW, srcH), GraphicsUnit.Pixel);
                }
            }

            // Get cursor position normalized to active monitor
            ushort curNormX = 0;
            ushort curNormY = 0;
            bool curVisible = false;
            try
            {
                NativeInterop.CURSORINFO ci = new NativeInterop.CURSORINFO();
                ci.cbSize = Marshal.SizeOf(typeof(NativeInterop.CURSORINFO));
                if (NativeInterop.GetCursorInfo(ref ci))
                {
                    curVisible = (ci.flags & NativeInterop.CURSOR_SHOWING) != 0;
                    int rx = ci.ptScreenPos.X - bounds.Left;
                    int ry = ci.ptScreenPos.Y - bounds.Top;
                    if (rx >= 0 && rx < srcW && ry >= 0 && ry < srcH)
                    {
                        curNormX = (ushort)Math.Round((rx / (double)Math.Max(1, srcW - 1)) * 65535.0);
                        curNormY = (ushort)Math.Round((ry / (double)Math.Max(1, srcH - 1)) * 65535.0);
                    }
                    else
                    {
                        curVisible = false;
                    }
                }
            }
            catch { }

            // Fast 64-point pixel + cursor hash to avoid sending duplicate static frames
            ulong hash = ComputeFastHash(_dstBmp, curNormX, curNormY, curVisible);
            long nowTicks = DateTime.UtcNow.Ticks;
            bool configChanged = (monitorIdx != _lastMonitorIdx || quality != _lastQuality || maxWidth != _lastMaxW);
            bool keepaliveDue = (nowTicks - _lastForcedSendTicks) >= TimeSpan.TicksPerMillisecond * 900;

            if (!configChanged && !keepaliveDue && hash == _lastHash)
            {
                skipped = true;
                return null;
            }

            _lastHash = hash;
            _lastMonitorIdx = monitorIdx;
            _lastQuality = quality;
            _lastMaxW = maxWidth;
            _lastForcedSendTicks = nowTicks;

            _jpegStream.SetLength(0);
            using (EncoderParameters eps = new EncoderParameters(1))
            {
                eps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                if (_jpegCodec != null)
                {
                    _dstBmp.Save(_jpegStream, _jpegCodec, eps);
                }
                else
                {
                    _dstBmp.Save(_jpegStream, ImageFormat.Jpeg);
                }
            }

            _frameSeq++;
            frameSeqOut = _frameSeq;
            widthOut = dstW;
            heightOut = dstH;

            byte[] rawBuf = _jpegStream.GetBuffer();
            int jpegLen = (int)_jpegStream.Length;
            return BinaryProtocol.EncodeVideoFrame(
                _frameSeq,
                (byte)(monitorIdx & 0xFF),
                curNormX,
                curNormY,
                (ushort)dstW,
                (ushort)dstH,
                curVisible,
                rawBuf,
                jpegLen);
        }

        private void EnsureBitmaps(int srcW, int srcH, int dstW, int dstH)
        {
            if (_srcBmp == null || _srcW != srcW || _srcH != srcH)
            {
                if (_srcBmp != null) _srcBmp.Dispose();
                _srcBmp = new Bitmap(srcW, srcH, PixelFormat.Format32bppRgb);
                _srcW = srcW;
                _srcH = srcH;
            }
            if (_dstBmp == null || _dstW != dstW || _dstH != dstH)
            {
                if (_dstBmp != null) _dstBmp.Dispose();
                _dstBmp = new Bitmap(dstW, dstH, PixelFormat.Format32bppRgb);
                _dstW = dstW;
                _dstH = dstH;
            }
        }

        private static ulong ComputeFastHash(Bitmap bmp, ushort curX, ushort curY, bool curVis)
        {
            ulong h = 14695981039346656037UL;
            h ^= curX; h *= 1099511628211UL;
            h ^= curY; h *= 1099511628211UL;
            h ^= (curVis ? 1UL : 0UL); h *= 1099511628211UL;

            int w = bmp.Width;
            int hPx = bmp.Height;
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, hPx), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                IntPtr scan0 = bd.Scan0;
                int stride = bd.Stride;
                for (int gy = 0; gy < 8; gy++)
                {
                    int y = (gy * (hPx - 1)) / 7;
                    for (int gx = 0; gx < 8; gx++)
                    {
                        int x = (gx * (w - 1)) / 7;
                        int px = Marshal.ReadInt32(scan0, y * stride + x * 4);
                        h ^= (uint)px;
                        h *= 1099511628211UL;
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return h;
        }

        public void Dispose()
        {
            if (_srcBmp != null) { _srcBmp.Dispose(); _srcBmp = null; }
            if (_dstBmp != null) { _dstBmp.Dispose(); _dstBmp = null; }
            _jpegStream.Dispose();
        }
    }
}
