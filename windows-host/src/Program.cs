using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using Forms = System.Windows.Forms;

namespace PadLinkHost
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool headless = false;
            bool minimized = false;
            bool dryRunInput = false;
            bool selfTest = false;
            bool disableBle = false;
            int portOverride = 0;
            int udpOverride = 0;
            string pinOverride = null;
            string relayOverride = null;
            string deviceIdOverride = null;
            string readyFile = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--self-test") selfTest = true;
                else if (a == "--headless") headless = true;
                else if (a == "--minimized") minimized = true;
                else if (a == "--dry-run-input") dryRunInput = true;
                else if (a == "--no-ble") disableBle = true;
                else if (a == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out portOverride);
                else if (a == "--udp-port" && i + 1 < args.Length) int.TryParse(args[++i], out udpOverride);
                else if (a == "--pin" && i + 1 < args.Length) pinOverride = args[++i];
                else if (a == "--relay" && i + 1 < args.Length) relayOverride = args[++i];
                else if (a == "--device-id" && i + 1 < args.Length) deviceIdOverride = args[++i];
                else if (a == "--ready-file" && i + 1 < args.Length) readyFile = args[++i];
            }

            if (selfTest)
            {
                return RunSelfTest();
            }

            HostConfig cfg = headless ? new HostConfig() : HostConfig.LoadOrCreate();
            if (headless) cfg.EnsureDefaults();
            if (portOverride > 0) cfg.TcpPort = portOverride;
            if (udpOverride > 0) cfg.UdpPort = udpOverride;
            if (!string.IsNullOrEmpty(pinOverride)) cfg.PinCode = pinOverride;
            if (!string.IsNullOrEmpty(deviceIdOverride)) cfg.DeviceId = deviceIdOverride;
            if (!string.IsNullOrEmpty(relayOverride))
            {
                cfg.RelayUrl = relayOverride;
                cfg.RelayEnabled = true;
            }

            if (headless)
            {
                using (HostController controller = new HostController(cfg, dryRunInput, false, !disableBle))
                {
                    controller.Start();
                    if (!string.IsNullOrEmpty(readyFile))
                    {
                        try { File.WriteAllText(readyFile, controller.Discovery.BuildHostInfoJson(), Encoding.UTF8); } catch { }
                    }
                    Console.WriteLine("PADLINK_HOST_READY " + cfg.DeviceId + " TCP=" + cfg.TcpPort + " UDP=" + cfg.UdpPort);
                    Console.Out.Flush();
                    ManualResetEvent wait = new ManualResetEvent(false);
                    Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e)
                    {
                        e.Cancel = true;
                        wait.Set();
                    };
                    wait.WaitOne();
                }
                return 0;
            }

            bool createdNew;
            using (Mutex single = new Mutex(true, "PadLinkHost_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("PadLink 灵控被控端已在系统托盘运行中。", "PadLink", MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }

                HostController controller = new HostController(cfg, dryRunInput, true, !disableBle);
                controller.Start();

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                MainWindow win = null;
                Forms.NotifyIcon tray = null;

                Action exitApp = delegate()
                {
                    if (tray != null)
                    {
                        tray.Visible = false;
                        tray.Dispose();
                        tray = null;
                    }
                    if (win != null) win.ForceClose();
                    controller.Dispose();
                    app.Shutdown();
                };

                win = new MainWindow(controller, exitApp);

                tray = new Forms.NotifyIcon();
                tray.Icon = BuildTrayIcon();
                tray.Text = "PadLink 灵控 (" + cfg.DeviceId + " · PIN: " + cfg.PinCode + ")";
                tray.Visible = true;

                Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
                menu.Items.Add("打开控制面板", null, delegate(object s, EventArgs e)
                {
                    win.Show();
                    win.Activate();
                });
                menu.Items.Add("复制配对链接", null, delegate(object s, EventArgs e)
                {
                    try { Clipboard.SetText(controller.BuildCurrentPairingUri()); } catch { }
                });
                menu.Items.Add("刷新 PIN 配对码", null, delegate(object s, EventArgs e)
                {
                    controller.RefreshPin();
                    tray.Text = "PadLink 灵控 (" + cfg.DeviceId + " · PIN: " + cfg.PinCode + ")";
                });
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("退出 PadLink", null, delegate(object s, EventArgs e) { exitApp(); });
                tray.ContextMenuStrip = menu;
                tray.DoubleClick += delegate(object s, EventArgs e)
                {
                    win.Show();
                    win.Activate();
                };

                if (!minimized)
                {
                    win.Show();
                }

                app.Run();
                return 0;
            }
        }

        private static Icon BuildTrayIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (Brush bg = new SolidBrush(Color.FromArgb(14, 165, 233)))
                {
                    g.FillEllipse(bg, 2, 2, 28, 28);
                }
                using (Pen pen = new Pen(Color.White, 2.5f))
                {
                    g.DrawRectangle(pen, 8, 9, 16, 12);
                    g.DrawLine(pen, 13, 24, 19, 24);
                }
                IntPtr hIcon = bmp.GetHicon();
                return Icon.FromHandle(hIcon);
            }
        }

        private static int RunSelfTest()
        {
            List<string> results = new List<string>();
            try
            {
                // 1. Struct ABI check on x64
                int szInfo = Marshal.SizeOf(typeof(NativeInterop.POINTER_INFO));
                int szPen = Marshal.SizeOf(typeof(NativeInterop.POINTER_PEN_INFO));
                int szType = Marshal.SizeOf(typeof(NativeInterop.POINTER_TYPE_INFO));
                results.Add("POINTER_INFO=" + szInfo + " POINTER_PEN_INFO=" + szPen + " POINTER_TYPE_INFO=" + szType + " SupportsSyntheticPen=" + NativeInterop.SupportsSyntheticPen);
                if (szType != 152) throw new Exception("Unexpected POINTER_TYPE_INFO size: " + szType);

                // 2. HMAC-SHA256 deterministic vector (shared with Swift ProtocolSelfTest.swift)
                string hmac = BinaryProtocol.ComputeHmacSha256Hex("123456", "0102030405060708090a0b0c0d0e0f10:ipad-test-01");
                if (!BinaryProtocol.VerifyAuthProof("0102030405060708090a0b0c0d0e0f10", "ipad-test-01", "123456", hmac))
                    throw new Exception("HMAC verify failed");
                results.Add("HMAC_VECTOR=" + hmac);

                // 3. Binary codec checks (0x06 Apple Pencil 11 bytes + 0x05 Chinese UTF-8)
                byte[] stylus = new byte[11];
                stylus[0] = 0x06;
                BinaryProtocol.WriteUInt16LE(stylus, 1, 32768);
                BinaryProtocol.WriteUInt16LE(stylus, 3, 16384);
                BinaryProtocol.WriteUInt16LE(stylus, 5, 820);
                stylus[7] = unchecked((byte)(sbyte)15);
                stylus[8] = unchecked((byte)(sbyte)-22);
                stylus[9] = 0x12; // ContactMove + UseWindowsInkPen
                DecodedInputPacket dp = BinaryProtocol.Decode(stylus, 0, stylus.Length);
                if (dp == null || dp.NormX != 32768 || dp.NormY != 16384 || dp.Pressure != 820 || dp.TiltX != 15 || dp.TiltY != -22 || dp.Flags != 0x12)
                    throw new Exception("Stylus decode mismatch");
                results.Add("STYLUS_DECODE=OK");

                // 4. QR code matrix generation check
                string uri = "padlink://pair?id=PL-TEST01&name=WorkPC&port=9870&pin=123456&ips=192.168.1.10,172.20.10.2";
                bool[,] mat = QrCodeGenerator.EncodeMatrix(uri);
                int qrSize = mat.GetLength(0);
                if (qrSize < 21 || !mat[0, 0] || !mat[0, 6] || !mat[6, 0])
                    throw new Exception("Invalid QR finder pattern");
                results.Add("QR_SIZE=" + qrSize);

                // 5. Monitor enumeration check
                List<MonitorDescriptor> mons = ScreenStreamer.GetMonitors();
                results.Add("MONITORS=" + mons.Count);

                // 6. Endpoint classification check
                List<EndpointInfo> eps = NetworkDiscovery.EnumerateEndpoints();
                results.Add("ENDPOINTS=" + eps.Count);

                string summary = "SELFTEST_PASS\n" + string.Join("\n", results.ToArray());
                Console.WriteLine(summary);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("SELFTEST_FAIL: " + ex);
                return 1;
            }
        }
    }
}
