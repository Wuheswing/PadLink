using System;
using System.Runtime.InteropServices;

namespace PadLinkHost
{
    public static class NativeInterop
    {
        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;

        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint MOUSEEVENTF_HWHEEL = 0x01000;
        public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_UNICODE = 0x0004;
        public const uint KEYEVENTF_SCANCODE = 0x0008;

        public const uint MAPVK_VK_TO_VSC = 0;

        public const int SM_XVIRTUALSCREEN = 76;
        public const int SM_YVIRTUALSCREEN = 77;
        public const int SM_CXVIRTUALSCREEN = 78;
        public const int SM_CYVIRTUALSCREEN = 79;

        public const uint PT_PEN = 3;
        public const uint POINTER_FEEDBACK_DEFAULT = 1;

        public const uint POINTER_FLAG_NONE = 0x00000000;
        public const uint POINTER_FLAG_NEW = 0x00000001;
        public const uint POINTER_FLAG_INRANGE = 0x00000002;
        public const uint POINTER_FLAG_INCONTACT = 0x00000004;
        public const uint POINTER_FLAG_FIRSTBUTTON = 0x00000010;
        public const uint POINTER_FLAG_SECONDBUTTON = 0x00000020;
        public const uint POINTER_FLAG_PRIMARY = 0x00002000;
        public const uint POINTER_FLAG_DOWN = 0x00010000;
        public const uint POINTER_FLAG_UPDATE = 0x00020000;
        public const uint POINTER_FLAG_UP = 0x00040000;

        public const uint PEN_FLAG_NONE = 0x00000000;
        public const uint PEN_FLAG_BARREL = 0x00000001;
        public const uint PEN_FLAG_INVERTED = 0x00000002;
        public const uint PEN_FLAG_ERASER = 0x00000004;

        public const uint PEN_MASK_NONE = 0x00000000;
        public const uint PEN_MASK_PRESSURE = 0x00000001;
        public const uint PEN_MASK_ROTATION = 0x00000002;
        public const uint PEN_MASK_TILT_X = 0x00000004;
        public const uint PEN_MASK_TILT_Y = 0x00000008;

        public const int CURSOR_SHOWING = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct CURSORINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hCursor;
            public POINT ptScreenPos;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        // Exact WinUser.h x64 layout: sizeof(POINTER_INFO) == 96
        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_INFO
        {
            public uint pointerType;
            public uint pointerId;
            public uint frameId;
            public uint pointerFlags;
            public IntPtr sourceDevice;
            public IntPtr hwndTarget;
            public POINT ptPixelLocation;
            public POINT ptHimetricLocation;
            public POINT ptPixelLocationRaw;
            public POINT ptHimetricLocationRaw;
            public uint dwTime;
            public uint historyCount;
            public int InputData;
            public uint dwKeyStates;
            public ulong PerformanceCount;
            public int ButtonChangeType;
        }

        // Exact WinUser.h x64 layout: sizeof(POINTER_PEN_INFO) == 120
        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_PEN_INFO
        {
            public POINTER_INFO pointerInfo;
            public uint penFlags;
            public uint penMask;
            public uint pressure;
            public uint rotation;
            public int tiltX;
            public int tiltY;
        }

        // Exact WinUser.h x64 layout: sizeof(POINTER_TYPE_INFO) == 152 (union padded for POINTER_TOUCH_INFO)
        [StructLayout(LayoutKind.Explicit, Size = 152)]
        public struct POINTER_TYPE_INFO
        {
            [FieldOffset(0)]
            public uint type;
            [FieldOffset(8)]
            public POINTER_PEN_INFO penInfo;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate IntPtr CreateSyntheticPointerDeviceDelegate(uint pointerType, uint maxCount, uint mode);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate bool InjectSyntheticPointerInputDelegate(IntPtr device, [In] POINTER_TYPE_INFO[] pointerInfo, uint count);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate void DestroySyntheticPointerDeviceDelegate(IntPtr device);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        public static extern bool LockWorkStation();

        [DllImport("user32.dll")]
        public static extern bool GetCursorInfo(ref CURSORINFO pci);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        public static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        public static readonly CreateSyntheticPointerDeviceDelegate CreateSyntheticPointerDeviceFn;
        public static readonly InjectSyntheticPointerInputDelegate InjectSyntheticPointerInputFn;
        public static readonly DestroySyntheticPointerDeviceDelegate DestroySyntheticPointerDeviceFn;
        public static readonly bool SupportsSyntheticPen;

        static NativeInterop()
        {
            try
            {
                IntPtr user32 = GetModuleHandle("user32.dll");
                if (user32 != IntPtr.Zero)
                {
                    IntPtr pCreate = GetProcAddress(user32, "CreateSyntheticPointerDevice");
                    IntPtr pInject = GetProcAddress(user32, "InjectSyntheticPointerInput");
                    IntPtr pDestroy = GetProcAddress(user32, "DestroySyntheticPointerDevice");
                    if (pCreate != IntPtr.Zero && pInject != IntPtr.Zero)
                    {
                        CreateSyntheticPointerDeviceFn = (CreateSyntheticPointerDeviceDelegate)Marshal.GetDelegateForFunctionPointer(pCreate, typeof(CreateSyntheticPointerDeviceDelegate));
                        InjectSyntheticPointerInputFn = (InjectSyntheticPointerInputDelegate)Marshal.GetDelegateForFunctionPointer(pInject, typeof(InjectSyntheticPointerInputDelegate));
                        if (pDestroy != IntPtr.Zero)
                        {
                            DestroySyntheticPointerDeviceFn = (DestroySyntheticPointerDeviceDelegate)Marshal.GetDelegateForFunctionPointer(pDestroy, typeof(DestroySyntheticPointerDeviceDelegate));
                        }
                        SupportsSyntheticPen = true;
                    }
                }
            }
            catch
            {
                SupportsSyntheticPen = false;
            }
        }
    }
}
