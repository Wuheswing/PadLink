using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PadLinkHost
{
    public class MainWindow : Window
    {
        private readonly HostController _controller;
        private readonly Action _onExitRequested;
        private readonly DispatcherTimer _refreshTimer;
        private bool _allowClose;

        private Image _qrImage;
        private TextBlock _pinText;
        private TextBlock _deviceIdText;
        private TextBlock _bleStatusText;
        private TextBlock _relayStatusText;
        private StackPanel _endpointsPanel;
        private StackPanel _sessionsPanel;
        private StackPanel _trustedPanel;
        private CheckBox _relayCheck;
        private TextBox _relayUrlBox;
        private TextBox _relayKeyBox;
        private ComboBox _fpsCombo;
        private ComboBox _qualityCombo;
        private CheckBox _autoStartCheck;
        private TextBlock _toastText;

        private static readonly Brush BgDark = new SolidColorBrush(Color.FromRgb(11, 16, 30));
        private static readonly Brush CardBg = new SolidColorBrush(Color.FromRgb(20, 28, 46));
        private static readonly Brush CardBorder = new SolidColorBrush(Color.FromRgb(38, 51, 78));
        private static readonly Brush AccentBlue = new SolidColorBrush(Color.FromRgb(56, 189, 248));
        private static readonly Brush AccentGreen = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        private static readonly Brush TextPrimary = new SolidColorBrush(Color.FromRgb(241, 245, 249));
        private static readonly Brush TextMuted = new SolidColorBrush(Color.FromRgb(148, 163, 184));

        public MainWindow(HostController controller, Action onExitRequested)
        {
            _controller = controller;
            _onExitRequested = onExitRequested;

            Title = "PadLink 灵控 · Windows 被控端";
            Width = 960;
            Height = 680;
            MinWidth = 860;
            MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BgDark;
            Foreground = TextPrimary;
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

            BuildUI();
            RefreshAll();

            _controller.StateChanged += delegate()
            {
                Dispatcher.BeginInvoke(new Action(RefreshDynamicState));
            };

            _refreshTimer = new DispatcherTimer();
            _refreshTimer.Interval = TimeSpan.FromSeconds(2);
            _refreshTimer.Tick += delegate(object s, EventArgs e) { RefreshDynamicState(); };
            _refreshTimer.Start();

            Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (!_allowClose)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
        }

        public void ForceClose()
        {
            _allowClose = true;
            _refreshTimer.Stop();
            Close();
        }

        private void BuildUI()
        {
            Grid root = new Grid();
            root.Margin = new Thickness(20);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header
            Grid header = new Grid();
            header.Margin = new Thickness(0, 0, 0, 16);
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleStack = new StackPanel();
            TextBlock hTitle = new TextBlock
            {
                Text = "PadLink 灵控 · 电脑被控端",
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimary
            };
            TextBlock hSub = new TextBlock
            {
                Text = "支持蓝牙 BLE、同一 Wi-Fi、USB/热点直连、Tailscale 及跨网自建中继",
                FontSize = 12,
                Foreground = TextMuted,
                Margin = new Thickness(0, 4, 0, 0)
            };
            titleStack.Children.Add(hTitle);
            titleStack.Children.Add(hSub);
            Grid.SetColumn(titleStack, 0);
            header.Children.Add(titleStack);

            StackPanel hdrBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Button minBtn = MakeButton("最小化到托盘", false);
            minBtn.Click += delegate(object s, RoutedEventArgs e) { Hide(); };
            Button exitBtn = MakeButton("退出服务", false);
            exitBtn.Margin = new Thickness(8, 0, 0, 0);
            exitBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                if (_onExitRequested != null) _onExitRequested();
            };
            hdrBtns.Children.Add(minBtn);
            hdrBtns.Children.Add(exitBtn);
            Grid.SetColumn(hdrBtns, 1);
            header.Children.Add(hdrBtns);
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // Body 2 columns
            Grid body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            // Left Column: QR Pairing Card
            Border qrCard = MakeCard();
            StackPanel qrStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            qrStack.Children.Add(new TextBlock
            {
                Text = "iPad 扫码一键配对",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12)
            });

            Border qrFrame = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10),
                Width = 228,
                Height = 228,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _qrImage = new Image { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(_qrImage, BitmapScalingMode.NearestNeighbor);
            qrFrame.Child = _qrImage;
            qrStack.Children.Add(qrFrame);

            _deviceIdText = new TextBlock
            {
                FontSize = 12,
                Foreground = TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 2)
            };
            qrStack.Children.Add(_deviceIdText);

            TextBlock pinLabel = new TextBlock
            {
                Text = "6 位安全配对码 (PIN)",
                FontSize = 12,
                Foreground = TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 2)
            };
            qrStack.Children.Add(pinLabel);

            _pinText = new TextBlock
            {
                FontSize = 30,
                FontWeight = FontWeights.Bold,
                Foreground = AccentBlue,
                HorizontalAlignment = HorizontalAlignment.Center,
                FontFamily = new FontFamily("Consolas, Segoe UI")
            };
            qrStack.Children.Add(_pinText);

            StackPanel qrBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
            Button copyLinkBtn = MakeButton("复制配对链接", true);
            copyLinkBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                try
                {
                    Clipboard.SetText(_controller.BuildCurrentPairingUri());
                    ShowToast("已复制 padlink:// 配对链接到剪贴板");
                }
                catch { }
            };
            Button refreshPinBtn = MakeButton("刷新 PIN", false);
            refreshPinBtn.Margin = new Thickness(8, 0, 0, 0);
            refreshPinBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                _controller.RefreshPin();
                RefreshAll();
                ShowToast("配对码与二维码已更新");
            };
            qrBtns.Children.Add(copyLinkBtn);
            qrBtns.Children.Add(refreshPinBtn);
            qrStack.Children.Add(qrBtns);

            // Stream preset controls
            Border divider = new Border { Height = 1, Background = CardBorder, Margin = new Thickness(0, 16, 0, 12), Width = 270 };
            qrStack.Children.Add(divider);

            Grid presetGrid = new Grid { Width = 270 };
            presetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            presetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel fpsStack = new StackPanel();
            fpsStack.Children.Add(new TextBlock { Text = "默认帧率", FontSize = 11, Foreground = TextMuted, Margin = new Thickness(0, 0, 0, 4) });
            _fpsCombo = new ComboBox { ItemsSource = new int[] { 20, 30, 45, 60 }, SelectedItem = _controller.Config.DefaultFps };
            _fpsCombo.SelectionChanged += delegate(object s, SelectionChangedEventArgs e)
            {
                if (_fpsCombo.SelectedItem is int)
                {
                    _controller.Config.DefaultFps = (int)_fpsCombo.SelectedItem;
                    _controller.Config.Save();
                }
            };
            fpsStack.Children.Add(_fpsCombo);
            Grid.SetColumn(fpsStack, 0);
            presetGrid.Children.Add(fpsStack);

            StackPanel qStack = new StackPanel();
            qStack.Children.Add(new TextBlock { Text = "默认画质 (JPEG)", FontSize = 11, Foreground = TextMuted, Margin = new Thickness(0, 0, 0, 4) });
            _qualityCombo = new ComboBox { ItemsSource = new int[] { 45, 65, 80, 90 }, SelectedItem = _controller.Config.DefaultQuality };
            _qualityCombo.SelectionChanged += delegate(object s, SelectionChangedEventArgs e)
            {
                if (_qualityCombo.SelectedItem is int)
                {
                    _controller.Config.DefaultQuality = (int)_qualityCombo.SelectedItem;
                    _controller.Config.Save();
                }
            };
            qStack.Children.Add(_qualityCombo);
            Grid.SetColumn(qStack, 2);
            presetGrid.Children.Add(qStack);
            qrStack.Children.Add(presetGrid);

            _autoStartCheck = new CheckBox
            {
                Content = "开机自启并最小化到系统托盘",
                Foreground = TextPrimary,
                FontSize = 12,
                Margin = new Thickness(0, 14, 0, 0),
                IsChecked = HostConfig.IsAutoStartEnabled(),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _autoStartCheck.Checked += delegate(object s, RoutedEventArgs e) { HostConfig.SetAutoStart(true); ShowToast("已开启开机自启"); };
            _autoStartCheck.Unchecked += delegate(object s, RoutedEventArgs e) { HostConfig.SetAutoStart(false); ShowToast("已关闭开机自启"); };
            qrStack.Children.Add(_autoStartCheck);

            qrCard.Child = qrStack;
            Grid.SetColumn(qrCard, 0);
            body.Children.Add(qrCard);

            // Right Column: Scrollable channels + relay + sessions
            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel rightStack = new StackPanel();

            // Multi-channel endpoints card
            Border netCard = MakeCard();
            netCard.Margin = new Thickness(0, 0, 0, 14);
            StackPanel netStack = new StackPanel();
            netStack.Children.Add(new TextBlock { Text = "多通道连接状态", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary, Margin = new Thickness(0, 0, 0, 10) });

            Border bleRow = MakeStatusRow("蓝牙 BLE (近场发现 / 无网触控板 / 压感数位板)");
            _bleStatusText = new TextBlock { FontSize = 12, Foreground = AccentGreen, Margin = new Thickness(0, 2, 0, 0) };
            ((StackPanel)bleRow.Child).Children.Add(_bleStatusText);
            netStack.Children.Add(bleRow);

            _endpointsPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            netStack.Children.Add(_endpointsPanel);
            netCard.Child = netStack;
            rightStack.Children.Add(netCard);

            // Cross-network Relay card
            Border relayCard = MakeCard();
            relayCard.Margin = new Thickness(0, 0, 0, 14);
            StackPanel relayStack = new StackPanel();
            Grid relayHdr = new Grid();
            relayHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            relayHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            relayHdr.Children.Add(new TextBlock { Text = "异地跨网自建中继 (Relay)", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary });
            _relayStatusText = new TextBlock { FontSize = 12, Foreground = TextMuted, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_relayStatusText, 1);
            relayHdr.Children.Add(_relayStatusText);
            relayStack.Children.Add(relayHdr);

            _relayCheck = new CheckBox
            {
                Content = "启用跨网中继连接（需配合 padlink-relay 部署至公网服务器）",
                Foreground = TextMuted,
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 8),
                IsChecked = _controller.Config.RelayEnabled
            };
            relayStack.Children.Add(_relayCheck);

            Grid rFields = new Grid();
            rFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            rFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            rFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            rFields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _relayUrlBox = MakeTextBox(_controller.Config.RelayUrl, "wss://relay.example.com");
            Grid.SetColumn(_relayUrlBox, 0);
            rFields.Children.Add(_relayUrlBox);

            _relayKeyBox = MakeTextBox(_controller.Config.RelayKey, "访问密钥 (可选)");
            Grid.SetColumn(_relayKeyBox, 2);
            rFields.Children.Add(_relayKeyBox);

            Button applyRelayBtn = MakeButton("保存并应用", true);
            applyRelayBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                _controller.ApplyRelaySettings(_relayCheck.IsChecked == true, _relayUrlBox.Text, _relayKeyBox.Text);
                RefreshAll();
                ShowToast("已保存跨网中继配置");
            };
            Grid.SetColumn(applyRelayBtn, 4);
            rFields.Children.Add(applyRelayBtn);
            relayStack.Children.Add(rFields);
            relayCard.Child = relayStack;
            rightStack.Children.Add(relayCard);

            // Active sessions card
            Border sessCard = MakeCard();
            sessCard.Margin = new Thickness(0, 0, 0, 14);
            StackPanel sessStack = new StackPanel();
            sessStack.Children.Add(new TextBlock { Text = "当前在线控制端", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary, Margin = new Thickness(0, 0, 0, 8) });
            _sessionsPanel = new StackPanel();
            sessStack.Children.Add(_sessionsPanel);
            sessCard.Child = sessStack;
            rightStack.Children.Add(sessCard);

            // Trusted devices card
            Border trustCard = MakeCard();
            StackPanel trustStack = new StackPanel();
            trustStack.Children.Add(new TextBlock { Text = "已授权免密设备", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary, Margin = new Thickness(0, 0, 0, 8) });
            _trustedPanel = new StackPanel();
            trustStack.Children.Add(_trustedPanel);
            trustCard.Child = trustStack;
            rightStack.Children.Add(trustCard);

            scroll.Content = rightStack;
            Grid.SetColumn(scroll, 2);
            body.Children.Add(scroll);

            // Footer toast
            _toastText = new TextBlock
            {
                Text = "提示：若同一 Wi-Fi 无法发现电脑，请检查 Windows 防火墙是否放行 PadLinkHost.exe (TCP 9870 / UDP 9871)。",
                FontSize = 12,
                Foreground = TextMuted,
                Margin = new Thickness(0, 12, 0, 0)
            };
            Grid.SetRow(_toastText, 2);
            root.Children.Add(_toastText);

            Content = root;
        }

        private void ShowToast(string msg)
        {
            _toastText.Text = msg;
            _toastText.Foreground = AccentBlue;
        }

        private void RefreshAll()
        {
            string uri = _controller.BuildCurrentPairingUri();
            try
            {
                _qrImage.Source = QrCodeGenerator.RenderToBitmapSource(uri, 6);
            }
            catch { }
            _deviceIdText.Text = "设备 ID: " + _controller.Config.DeviceId + "  ·  端口 " + _controller.Config.TcpPort;
            _pinText.Text = _controller.Config.PinCode;
            RefreshDynamicState();
        }

        private void RefreshDynamicState()
        {
            _bleStatusText.Text = _controller.BleServer.Status;
            _relayStatusText.Text = _controller.Relay.Status;

            // Endpoints
            _endpointsPanel.Children.Clear();
            List<EndpointInfo> eps = NetworkDiscovery.EnumerateEndpoints();
            if (eps.Count == 0)
            {
                _endpointsPanel.Children.Add(new TextBlock { Text = "未检测到活动 IPv4 网卡（可使用蓝牙 BLE 近场直连）", FontSize = 12, Foreground = TextMuted });
            }
            else
            {
                for (int i = 0; i < eps.Count; i++)
                {
                    EndpointInfo ep = eps[i];
                    Border row = MakeStatusRow(ep.Label + "  (" + ep.AdapterName + ")");
                    ((StackPanel)row.Child).Children.Add(new TextBlock
                    {
                        Text = ep.Ip + ":" + _controller.Config.TcpPort,
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = AccentBlue,
                        FontFamily = new FontFamily("Consolas, Segoe UI"),
                        Margin = new Thickness(0, 2, 0, 0)
                    });
                    row.Margin = new Thickness(0, 0, 0, 6);
                    _endpointsPanel.Children.Add(row);
                }
            }

            // Sessions
            _sessionsPanel.Children.Clear();
            List<ActiveSessionInfo> sessions = _controller.GetActiveSessions();
            int bleCount = _controller.BleServer.ActiveBleClientsCount;
            if (sessions.Count == 0 && bleCount == 0)
            {
                _sessionsPanel.Children.Add(new TextBlock { Text = "暂无设备连接，请在 iPad 端扫码或搜索本机", FontSize = 12, Foreground = TextMuted });
            }
            else
            {
                for (int i = 0; i < sessions.Count; i++)
                {
                    ActiveSessionInfo s = sessions[i];
                    Border row = MakeStatusRow(s.ClientName + "  ·  " + s.Channel);
                    ((StackPanel)row.Child).Children.Add(new TextBlock
                    {
                        Text = s.RemoteEndpoint + "  ·  " + s.Fps + " FPS",
                        FontSize = 11,
                        Foreground = AccentGreen,
                        Margin = new Thickness(0, 2, 0, 0)
                    });
                    row.Margin = new Thickness(0, 0, 0, 6);
                    _sessionsPanel.Children.Add(row);
                }
                if (bleCount > 0)
                {
                    Border brow = MakeStatusRow("蓝牙 BLE 直连会话");
                    ((StackPanel)brow.Child).Children.Add(new TextBlock { Text = "在线设备数: " + bleCount + " (无线触控板 / 数位板 / 键盘模式)", FontSize = 11, Foreground = AccentGreen });
                    _sessionsPanel.Children.Add(brow);
                }
            }

            // Trusted devices
            _trustedPanel.Children.Clear();
            if (_controller.Config.TrustedDevices.Count == 0)
            {
                _trustedPanel.Children.Add(new TextBlock { Text = "尚无已配对设备", FontSize = 12, Foreground = TextMuted });
            }
            else
            {
                for (int i = 0; i < _controller.Config.TrustedDevices.Count; i++)
                {
                    TrustedDevice td = _controller.Config.TrustedDevices[i];
                    string cid = td.ClientId;
                    Grid rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    StackPanel info = new StackPanel();
                    info.Children.Add(new TextBlock { Text = td.ClientName, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary });
                    info.Children.Add(new TextBlock { Text = "ID: " + cid, FontSize = 11, Foreground = TextMuted });
                    Grid.SetColumn(info, 0);
                    rowGrid.Children.Add(info);

                    Button revoke = MakeButton("撤销", false);
                    revoke.Padding = new Thickness(10, 4, 10, 4);
                    revoke.Click += delegate(object s, RoutedEventArgs e)
                    {
                        _controller.RevokeDevice(cid);
                        RefreshDynamicState();
                        ShowToast("已撤销设备授权");
                    };
                    Grid.SetColumn(revoke, 1);
                    rowGrid.Children.Add(revoke);

                    Border b = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(15, 22, 37)),
                        BorderBrush = CardBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 8, 10, 8),
                        Margin = new Thickness(0, 0, 0, 6),
                        Child = rowGrid
                    };
                    _trustedPanel.Children.Add(b);
                }
            }
        }

        private static Border MakeCard()
        {
            return new Border
            {
                Background = CardBg,
                BorderBrush = CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16)
            };
        }

        private static Border MakeStatusRow(string title)
        {
            StackPanel sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 12, Foreground = TextPrimary });
            return new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(15, 22, 37)),
                BorderBrush = CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Child = sp
            };
        }

        private static Button MakeButton(string text, bool primary)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(12, 6, 12, 6),
                FontSize = 12,
                Foreground = primary ? new SolidColorBrush(Color.FromRgb(11, 16, 30)) : TextPrimary,
                Background = primary ? AccentBlue : new SolidColorBrush(Color.FromRgb(30, 41, 66)),
                BorderBrush = primary ? AccentBlue : CardBorder,
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private static TextBox MakeTextBox(string text, string tooltip)
        {
            return new TextBox
            {
                Text = text ?? "",
                ToolTip = tooltip,
                Background = new SolidColorBrush(Color.FromRgb(15, 22, 37)),
                Foreground = TextPrimary,
                BorderBrush = CardBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center
            };
        }
    }
}
