using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PadLinkHost
{
    public class InputStats
    {
        public long MouseMoves;
        public long Clicks;
        public long Scrolls;
        public long KeyEvents;
        public long UnicodeChars;
        public long PenEvents;
        public int LastPenPressure;
        public int LastPenTiltX;
        public int LastPenTiltY;
        public int LastPenFlags;
        public long SystemActions;
        public string LastUnicodeText;
        public int LastSystemAction;

        public string ToJson()
        {
            return "{" +
                "\"mouseMoves\":" + MouseMoves + "," +
                "\"clicks\":" + Clicks + "," +
                "\"scrolls\":" + Scrolls + "," +
                "\"keyEvents\":" + KeyEvents + "," +
                "\"unicodeChars\":" + UnicodeChars + "," +
                "\"penEvents\":" + PenEvents + "," +
                "\"lastPenPressure\":" + LastPenPressure + "," +
                "\"lastPenTiltX\":" + LastPenTiltX + "," +
                "\"lastPenTiltY\":" + LastPenTiltY + "," +
                "\"lastPenFlags\":" + LastPenFlags + "," +
                "\"systemActions\":" + SystemActions + "," +
                "\"lastSystemAction\":" + LastSystemAction + "," +
                "\"lastUnicodeText\":\"" + MiniJson.Escape(LastUnicodeText ?? "") + "\"" +
                "}";
        }
    }

    public class SessionInputState
    {
        public readonly HashSet<ushort> HeldKeys = new HashSet<ushort>();
        public byte HeldMouseButtons;
        public bool PenInContact;
        public int LastPenX;
        public int LastPenY;
        public uint PenFrameId;
    }

    public class InputInjector : IDisposable
    {
        private readonly bool _dryRun;
        private readonly object _lock = new object();
        private IntPtr _penDevice = IntPtr.Zero;
        private bool _penInitAttempted;
        private uint _globalFrameId;
        private readonly InputStats _stats = new InputStats();
        private readonly Action _onCycleMonitor;

        private const ushort VK_SHIFT = 0x10;
        private const ushort VK_CONTROL = 0x11;
        private const ushort VK_MENU = 0x12;
        private const ushort VK_LWIN = 0x5B;
        private const ushort VK_LEFT = 0x25;
        private const ushort VK_RIGHT = 0x27;
        private const ushort VK_TAB = 0x09;
        private const ushort VK_D = 0x44;
        private const ushort VK_S = 0x53;
        private const ushort VK_VOLUME_MUTE = 0xAD;
        private const ushort VK_VOLUME_DOWN = 0xAE;
        private const ushort VK_VOLUME_UP = 0xAF;
        private const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
        private const ushort VK_MEDIA_PREV_TRACK = 0xB1;
        private const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

        public InputInjector(bool dryRun, Action onCycleMonitor)
        {
            _dryRun = dryRun;
            _onCycleMonitor = onCycleMonitor;
        }

        public InputStats GetStatsSnapshot()
        {
            lock (_lock)
            {
                InputStats copy = new InputStats();
                copy.MouseMoves = _stats.MouseMoves;
                copy.Clicks = _stats.Clicks;
                copy.Scrolls = _stats.Scrolls;
                copy.KeyEvents = _stats.KeyEvents;
                copy.UnicodeChars = _stats.UnicodeChars;
                copy.PenEvents = _stats.PenEvents;
                copy.LastPenPressure = _stats.LastPenPressure;
                copy.LastPenTiltX = _stats.LastPenTiltX;
                copy.LastPenTiltY = _stats.LastPenTiltY;
                copy.LastPenFlags = _stats.LastPenFlags;
                copy.SystemActions = _stats.SystemActions;
                copy.LastSystemAction = _stats.LastSystemAction;
                copy.LastUnicodeText = _stats.LastUnicodeText;
                return copy;
            }
        }

        public bool DryRun
        {
            get { return _dryRun; }
        }

        public void Dispatch(DecodedInputPacket pkt, SessionInputState state, int activeMonitorIdx)
        {
            if (pkt == null) return;
            if (state == null) state = new SessionInputState();

            switch (pkt.Opcode)
            {
                case ProtocolConstants.OpMouseMoveRel:
                    HandleMouseMoveRel(pkt.Dx, pkt.Dy);
                    break;
                case ProtocolConstants.OpMouseButton:
                    HandleMouseButton(pkt.Button, pkt.Action, pkt.Modifiers, state);
                    break;
                case ProtocolConstants.OpScroll:
                    HandleScroll(pkt.WheelY, pkt.WheelX, (pkt.Flags & 0x01) != 0);
                    break;
                case ProtocolConstants.OpKeyVk:
                    HandleKeyVk(pkt.VkCode, pkt.Action, pkt.Modifiers, state);
                    break;
                case ProtocolConstants.OpUnicodeText:
                    HandleUnicodeText(pkt.Text);
                    break;
                case ProtocolConstants.OpStylusAbs:
                    HandleStylus(pkt, state, activeMonitorIdx);
                    break;
                case ProtocolConstants.OpSystemAction:
                    HandleSystemAction(pkt.ActionId);
                    break;
            }
        }

        public void ReleaseAll(SessionInputState state)
        {
            if (state == null) return;
            lock (_lock)
            {
                if (state.PenInContact)
                {
                    if (!_dryRun)
                    {
                        InjectPenNative(state.LastPenX, state.LastPenY, 0, 0, 0, 3, false, false, state);
                    }
                    state.PenInContact = false;
                }
                if ((state.HeldMouseButtons & 1) != 0) SendMouseFlag(NativeInterop.MOUSEEVENTF_LEFTUP, 0);
                if ((state.HeldMouseButtons & 2) != 0) SendMouseFlag(NativeInterop.MOUSEEVENTF_RIGHTUP, 0);
                if ((state.HeldMouseButtons & 4) != 0) SendMouseFlag(NativeInterop.MOUSEEVENTF_MIDDLEUP, 0);
                state.HeldMouseButtons = 0;

                foreach (ushort vk in state.HeldKeys)
                {
                    SendKeyRaw(vk, true);
                }
                state.HeldKeys.Clear();
            }
        }

        private void HandleMouseMoveRel(short dx, short dy)
        {
            lock (_lock)
            {
                _stats.MouseMoves++;
                if (_dryRun) return;
                NativeInterop.INPUT[] inp = new NativeInterop.INPUT[1];
                inp[0].type = NativeInterop.INPUT_MOUSE;
                inp[0].U.mi.dx = dx;
                inp[0].U.mi.dy = dy;
                inp[0].U.mi.dwFlags = NativeInterop.MOUSEEVENTF_MOVE;
                NativeInterop.SendInput(1, inp, Marshal.SizeOf(typeof(NativeInterop.INPUT)));
            }
        }

        private void HandleMouseButton(byte button, byte action, byte modifiers, SessionInputState state)
        {
            lock (_lock)
            {
                _stats.Clicks++;
                if (_dryRun) return;

                uint downFlag = 0;
                uint upFlag = 0;
                byte maskBit = 0;
                if (button == 1) { downFlag = NativeInterop.MOUSEEVENTF_LEFTDOWN; upFlag = NativeInterop.MOUSEEVENTF_LEFTUP; maskBit = 1; }
                else if (button == 2) { downFlag = NativeInterop.MOUSEEVENTF_RIGHTDOWN; upFlag = NativeInterop.MOUSEEVENTF_RIGHTUP; maskBit = 2; }
                else if (button == 4) { downFlag = NativeInterop.MOUSEEVENTF_MIDDLEDOWN; upFlag = NativeInterop.MOUSEEVENTF_MIDDLEUP; maskBit = 4; }
                else return;

                List<ushort> modList = PushModifiers(modifiers);
                try
                {
                    if (action == 1)
                    {
                        SendMouseFlag(downFlag, 0);
                        state.HeldMouseButtons |= maskBit;
                    }
                    else if (action == 2)
                    {
                        SendMouseFlag(upFlag, 0);
                        state.HeldMouseButtons &= (byte)~maskBit;
                    }
                    else if (action == 3)
                    {
                        SendMouseFlag(downFlag, 0);
                        SendMouseFlag(upFlag, 0);
                    }
                    else if (action == 4)
                    {
                        SendMouseFlag(downFlag, 0);
                        SendMouseFlag(upFlag, 0);
                        Thread.Sleep(25);
                        SendMouseFlag(downFlag, 0);
                        SendMouseFlag(upFlag, 0);
                    }
                }
                finally
                {
                    PopModifiers(modList);
                }
            }
        }

        private void HandleScroll(short wheelY, short wheelX, bool zoomCtrl)
        {
            lock (_lock)
            {
                _stats.Scrolls++;
                if (_dryRun) return;

                if (zoomCtrl) SendKeyRaw(VK_CONTROL, false);
                try
                {
                    if (wheelY != 0)
                    {
                        SendMouseFlag(NativeInterop.MOUSEEVENTF_WHEEL, unchecked((uint)(int)wheelY));
                    }
                    if (wheelX != 0)
                    {
                        SendMouseFlag(NativeInterop.MOUSEEVENTF_HWHEEL, unchecked((uint)(int)wheelX));
                    }
                }
                finally
                {
                    if (zoomCtrl) SendKeyRaw(VK_CONTROL, true);
                }
            }
        }

        private void HandleKeyVk(ushort vk, byte action, byte modifiers, SessionInputState state)
        {
            if (vk == 0) return;
            lock (_lock)
            {
                _stats.KeyEvents++;
                if (_dryRun) return;

                if (action == 1)
                {
                    SendKeyRaw(vk, false);
                    state.HeldKeys.Add(vk);
                }
                else if (action == 2)
                {
                    SendKeyRaw(vk, true);
                    state.HeldKeys.Remove(vk);
                }
                else if (action == 3)
                {
                    List<ushort> modList = PushModifiers(modifiers);
                    try
                    {
                        SendKeyRaw(vk, false);
                        SendKeyRaw(vk, true);
                    }
                    finally
                    {
                        PopModifiers(modList);
                    }
                }
            }
        }

        private void HandleUnicodeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (_lock)
            {
                _stats.UnicodeChars += text.Length;
                _stats.LastUnicodeText = text;
                if (_dryRun) return;

                List<NativeInterop.INPUT> inputs = new List<NativeInterop.INPUT>(text.Length * 2);
                for (int i = 0; i < text.Length; i++)
                {
                    char ch = text[i];
                    if (ch == '\r') continue;
                    if (ch == '\n')
                    {
                        NativeInterop.INPUT enterDown = new NativeInterop.INPUT();
                        enterDown.type = NativeInterop.INPUT_KEYBOARD;
                        enterDown.U.ki.wVk = 0x0D;
                        enterDown.U.ki.wScan = (ushort)NativeInterop.MapVirtualKey(0x0D, NativeInterop.MAPVK_VK_TO_VSC);
                        inputs.Add(enterDown);

                        NativeInterop.INPUT enterUp = enterDown;
                        enterUp.U.ki.dwFlags = NativeInterop.KEYEVENTF_KEYUP;
                        inputs.Add(enterUp);
                        continue;
                    }
                    NativeInterop.INPUT down = new NativeInterop.INPUT();
                    down.type = NativeInterop.INPUT_KEYBOARD;
                    down.U.ki.wVk = 0;
                    down.U.ki.wScan = ch;
                    down.U.ki.dwFlags = NativeInterop.KEYEVENTF_UNICODE;
                    inputs.Add(down);

                    NativeInterop.INPUT up = down;
                    up.U.ki.dwFlags = NativeInterop.KEYEVENTF_UNICODE | NativeInterop.KEYEVENTF_KEYUP;
                    inputs.Add(up);
                }
                if (inputs.Count > 0)
                {
                    NativeInterop.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(NativeInterop.INPUT)));
                }
            }
        }

        private void HandleStylus(DecodedInputPacket pkt, SessionInputState state, int activeMonitorIdx)
        {
            Rectangle bounds = GetMonitorBounds(activeMonitorIdx);
            int px = bounds.Left + (int)Math.Round((pkt.NormX / 65535.0) * Math.Max(1, bounds.Width - 1));
            int py = bounds.Top + (int)Math.Round((pkt.NormY / 65535.0) * Math.Max(1, bounds.Height - 1));
            int phase = pkt.Flags & 0x03;
            bool isEraser = (pkt.Flags & 0x04) != 0;
            bool isBarrel = (pkt.Flags & 0x08) != 0;
            bool useWindowsInk = (pkt.Flags & 0x10) != 0;

            lock (_lock)
            {
                _stats.PenEvents++;
                _stats.LastPenPressure = pkt.Pressure;
                _stats.LastPenTiltX = pkt.TiltX;
                _stats.LastPenTiltY = pkt.TiltY;
                _stats.LastPenFlags = pkt.Flags;
                state.LastPenX = px;
                state.LastPenY = py;
                state.PenInContact = (phase == 1 || phase == 2);

                if (_dryRun) return;

                if (useWindowsInk && NativeInterop.SupportsSyntheticPen)
                {
                    bool ok = InjectPenNative(px, py, pkt.Pressure, pkt.TiltX, pkt.TiltY, phase, isEraser, isBarrel, state);
                    if (ok) return;
                }

                // Fallback: absolute virtual desktop mouse mapping
                int vx = NativeInterop.GetSystemMetrics(NativeInterop.SM_XVIRTUALSCREEN);
                int vy = NativeInterop.GetSystemMetrics(NativeInterop.SM_YVIRTUALSCREEN);
                int vw = Math.Max(1, NativeInterop.GetSystemMetrics(NativeInterop.SM_CXVIRTUALSCREEN) - 1);
                int vh = Math.Max(1, NativeInterop.GetSystemMetrics(NativeInterop.SM_CYVIRTUALSCREEN) - 1);

                int absX = (int)Math.Round(((px - vx) / (double)vw) * 65535.0);
                int absY = (int)Math.Round(((py - vy) / (double)vh) * 65535.0);
                if (absX < 0) absX = 0; if (absX > 65535) absX = 65535;
                if (absY < 0) absY = 0; if (absY > 65535) absY = 65535;

                NativeInterop.INPUT[] move = new NativeInterop.INPUT[1];
                move[0].type = NativeInterop.INPUT_MOUSE;
                move[0].U.mi.dx = absX;
                move[0].U.mi.dy = absY;
                move[0].U.mi.dwFlags = NativeInterop.MOUSEEVENTF_MOVE | NativeInterop.MOUSEEVENTF_ABSOLUTE | NativeInterop.MOUSEEVENTF_VIRTUALDESK;
                NativeInterop.SendInput(1, move, Marshal.SizeOf(typeof(NativeInterop.INPUT)));

                if (phase == 1)
                {
                    uint df = isBarrel ? NativeInterop.MOUSEEVENTF_RIGHTDOWN : NativeInterop.MOUSEEVENTF_LEFTDOWN;
                    SendMouseFlag(df, 0);
                    state.HeldMouseButtons |= (byte)(isBarrel ? 2 : 1);
                }
                else if (phase == 3)
                {
                    uint uf = isBarrel ? NativeInterop.MOUSEEVENTF_RIGHTUP : NativeInterop.MOUSEEVENTF_LEFTUP;
                    SendMouseFlag(uf, 0);
                    state.HeldMouseButtons &= (byte)~(isBarrel ? 2 : 1);
                }
            }
        }

        private bool InjectPenNative(int px, int py, ushort pressure, sbyte tiltX, sbyte tiltY, int phase, bool isEraser, bool isBarrel, SessionInputState state)
        {
            if (!_penInitAttempted)
            {
                _penInitAttempted = true;
                try
                {
                    _penDevice = NativeInterop.CreateSyntheticPointerDeviceFn(NativeInterop.PT_PEN, 1, NativeInterop.POINTER_FEEDBACK_DEFAULT);
                }
                catch
                {
                    _penDevice = IntPtr.Zero;
                }
            }
            if (_penDevice == IntPtr.Zero) return false;

            uint pFlags = NativeInterop.POINTER_FLAG_INRANGE;
            if (phase == 0)
            {
                pFlags |= NativeInterop.POINTER_FLAG_UPDATE;
            }
            else if (phase == 1)
            {
                pFlags |= NativeInterop.POINTER_FLAG_DOWN | NativeInterop.POINTER_FLAG_INCONTACT | NativeInterop.POINTER_FLAG_PRIMARY;
                pFlags |= isBarrel ? NativeInterop.POINTER_FLAG_SECONDBUTTON : NativeInterop.POINTER_FLAG_FIRSTBUTTON;
            }
            else if (phase == 2)
            {
                pFlags |= NativeInterop.POINTER_FLAG_UPDATE | NativeInterop.POINTER_FLAG_INCONTACT | NativeInterop.POINTER_FLAG_PRIMARY;
                pFlags |= isBarrel ? NativeInterop.POINTER_FLAG_SECONDBUTTON : NativeInterop.POINTER_FLAG_FIRSTBUTTON;
            }
            else
            {
                pFlags |= NativeInterop.POINTER_FLAG_UP;
            }

            uint penFlags = NativeInterop.PEN_FLAG_NONE;
            if (isBarrel) penFlags |= NativeInterop.PEN_FLAG_BARREL;
            if (isEraser) penFlags |= NativeInterop.PEN_FLAG_INVERTED | NativeInterop.PEN_FLAG_ERASER;

            _globalFrameId++;
            NativeInterop.POINTER_TYPE_INFO[] arr = new NativeInterop.POINTER_TYPE_INFO[1];
            arr[0].type = NativeInterop.PT_PEN;
            arr[0].penInfo.pointerInfo.pointerType = NativeInterop.PT_PEN;
            arr[0].penInfo.pointerInfo.pointerId = 1;
            arr[0].penInfo.pointerInfo.frameId = _globalFrameId;
            arr[0].penInfo.pointerInfo.pointerFlags = pFlags;
            arr[0].penInfo.pointerInfo.ptPixelLocation.X = px;
            arr[0].penInfo.pointerInfo.ptPixelLocation.Y = py;
            arr[0].penInfo.penFlags = penFlags;
            arr[0].penInfo.penMask = NativeInterop.PEN_MASK_PRESSURE | NativeInterop.PEN_MASK_TILT_X | NativeInterop.PEN_MASK_TILT_Y;
            arr[0].penInfo.pressure = (phase == 1 || phase == 2) ? (uint)Math.Min((int)pressure, 1024) : 0u;
            arr[0].penInfo.tiltX = tiltX;
            arr[0].penInfo.tiltY = tiltY;

            return NativeInterop.InjectSyntheticPointerInputFn(_penDevice, arr, 1);
        }

        private void HandleSystemAction(byte actionId)
        {
            lock (_lock)
            {
                _stats.SystemActions++;
                _stats.LastSystemAction = actionId;
            }
            if (actionId == 13)
            {
                if (_onCycleMonitor != null) _onCycleMonitor();
                return;
            }
            if (_dryRun) return;

            switch (actionId)
            {
                case 1: NativeInterop.LockWorkStation(); break;
                case 2: TapVk(VK_VOLUME_MUTE); break;
                case 3: TapVk(VK_VOLUME_DOWN); break;
                case 4: TapVk(VK_VOLUME_UP); break;
                case 5: TapVk(VK_MEDIA_PLAY_PAUSE); break;
                case 6: TapVk(VK_MEDIA_PREV_TRACK); break;
                case 7: TapVk(VK_MEDIA_NEXT_TRACK); break;
                case 8: SendChord(new ushort[] { VK_LWIN, VK_TAB }); break;
                case 9: SendChord(new ushort[] { VK_LWIN, VK_D }); break;
                case 10: SendChord(new ushort[] { VK_CONTROL, VK_LWIN, VK_LEFT }); break;
                case 11: SendChord(new ushort[] { VK_CONTROL, VK_LWIN, VK_RIGHT }); break;
                case 12: SendChord(new ushort[] { VK_LWIN, VK_SHIFT, VK_S }); break;
            }
        }

        private void TapVk(ushort vk)
        {
            SendKeyRaw(vk, false);
            SendKeyRaw(vk, true);
        }

        private void SendChord(ushort[] keys)
        {
            for (int i = 0; i < keys.Length; i++) SendKeyRaw(keys[i], false);
            for (int i = keys.Length - 1; i >= 0; i--) SendKeyRaw(keys[i], true);
        }

        private List<ushort> PushModifiers(byte modifiers)
        {
            List<ushort> pushed = new List<ushort>();
            if ((modifiers & 0x01) != 0) { SendKeyRaw(VK_CONTROL, false); pushed.Add(VK_CONTROL); }
            if ((modifiers & 0x02) != 0) { SendKeyRaw(VK_MENU, false); pushed.Add(VK_MENU); }
            if ((modifiers & 0x04) != 0) { SendKeyRaw(VK_SHIFT, false); pushed.Add(VK_SHIFT); }
            if ((modifiers & 0x08) != 0) { SendKeyRaw(VK_LWIN, false); pushed.Add(VK_LWIN); }
            return pushed;
        }

        private void PopModifiers(List<ushort> pushed)
        {
            for (int i = pushed.Count - 1; i >= 0; i--)
            {
                SendKeyRaw(pushed[i], true);
            }
        }

        private void SendMouseFlag(uint flags, uint mouseData)
        {
            NativeInterop.INPUT[] inp = new NativeInterop.INPUT[1];
            inp[0].type = NativeInterop.INPUT_MOUSE;
            inp[0].U.mi.dwFlags = flags;
            inp[0].U.mi.mouseData = mouseData;
            NativeInterop.SendInput(1, inp, Marshal.SizeOf(typeof(NativeInterop.INPUT)));
        }

        private void SendKeyRaw(ushort vk, bool keyUp)
        {
            NativeInterop.INPUT[] inp = new NativeInterop.INPUT[1];
            inp[0].type = NativeInterop.INPUT_KEYBOARD;
            inp[0].U.ki.wVk = vk;
            inp[0].U.ki.wScan = (ushort)NativeInterop.MapVirtualKey(vk, NativeInterop.MAPVK_VK_TO_VSC);
            uint flags = keyUp ? NativeInterop.KEYEVENTF_KEYUP : 0;
            if (IsExtendedKey(vk)) flags |= NativeInterop.KEYEVENTF_EXTENDEDKEY;
            inp[0].U.ki.dwFlags = flags;
            NativeInterop.SendInput(1, inp, Marshal.SizeOf(typeof(NativeInterop.INPUT)));
        }

        private static bool IsExtendedKey(ushort vk)
        {
            return vk == 0x21 || vk == 0x22 || vk == 0x23 || vk == 0x24 ||
                   vk == 0x25 || vk == 0x26 || vk == 0x27 || vk == 0x28 ||
                   vk == 0x2D || vk == 0x2E || vk == 0x5B || vk == 0x5C ||
                   vk == 0xA3 || vk == 0xA5 || vk == 0x6F || vk == 0x90 ||
                   vk == 0xAD || vk == 0xAE || vk == 0xAF || vk == 0xB0 ||
                   vk == 0xB1 || vk == 0xB2 || vk == 0xB3;
        }

        public static Rectangle GetMonitorBounds(int monitorIdx)
        {
            Screen[] screens = Screen.AllScreens;
            if (screens == null || screens.Length == 0)
            {
                return new Rectangle(0, 0, 1920, 1080);
            }
            if (monitorIdx < 0 || monitorIdx >= screens.Length)
            {
                return Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds : screens[0].Bounds;
            }
            return screens[monitorIdx].Bounds;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_penDevice != IntPtr.Zero && NativeInterop.DestroySyntheticPointerDeviceFn != null)
                {
                    try { NativeInterop.DestroySyntheticPointerDeviceFn(_penDevice); } catch { }
                    _penDevice = IntPtr.Zero;
                }
            }
        }
    }
}
