using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Thực thi thao tác chuột và bàn phím từ xa qua Win32 SendInput cho phiên hỗ trợ đã được Client chấp thuận.
/// CHỈ được gọi khi phiên đang Active và thanh cảnh báo màu đỏ đang hiển thị rõ ràng trên màn hình Client.
/// Không chặn/vượt UAC, không ghi nhận hay lưu nội dung phím bấm.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ConsentedRemoteInputExecutor
{
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    public static void Execute(RemoteInputCommandDto command)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        switch (command.EventType)
        {
            case RemoteInputEventType.MouseMove:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE, 0);
                break;

            case RemoteInputEventType.LeftDown:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_LEFTDOWN, 0);
                break;

            case RemoteInputEventType.LeftUp:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_LEFTUP, 0);
                break;

            case RemoteInputEventType.LeftDoubleClick:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_LEFTDOWN, 0);
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_LEFTUP, 0);
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_LEFTDOWN, 0);
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_LEFTUP, 0);
                break;

            case RemoteInputEventType.RightDown:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_RIGHTDOWN, 0);
                break;

            case RemoteInputEventType.RightUp:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_RIGHTUP, 0);
                break;

            case RemoteInputEventType.MiddleDown:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_MIDDLEDOWN, 0);
                break;

            case RemoteInputEventType.MiddleUp:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_MIDDLEUP, 0);
                break;

            case RemoteInputEventType.MouseWheel:
                SendMouse(command.NormalizedX, command.NormalizedY, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_WHEEL, unchecked((uint)command.WheelDelta));
                break;

            case RemoteInputEventType.KeyDown:
                SendKey(command.VirtualKeyCode, isKeyUp: false);
                break;

            case RemoteInputEventType.KeyUp:
                SendKey(command.VirtualKeyCode, isKeyUp: true);
                break;
        }
    }

    private static void SendMouse(double normalizedX, double normalizedY, uint flags, uint mouseData)
    {
        var absX = (int)Math.Round(Math.Clamp(normalizedX, 0.0, 1.0) * 65535.0);
        var absY = (int)Math.Round(Math.Clamp(normalizedY, 0.0, 1.0) * 65535.0);

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = absX,
                    dy = absY,
                    mouseData = mouseData,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

        _ = SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    private static void SendKey(ushort vk, bool isKeyUp)
    {
        if (vk == 0 || vk >= 0xFF)
        {
            return;
        }

        uint flags = isKeyUp ? KEYEVENTF_KEYUP : 0;
        if (IsExtendedKey(vk))
        {
            flags |= KEYEVENTF_EXTENDEDKEY;
        }

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, 0),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

        _ = SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    private static bool IsExtendedKey(ushort vk) =>
        vk is 0x21 or 0x22 or 0x23 or 0x24 // PageUp, PageDown, End, Home
            or 0x25 or 0x26 or 0x27 or 0x28 // Arrow keys
            or 0x2D or 0x2E                 // Insert, Delete
            or 0x5B or 0x5C or 0x5D         // LWin, RWin, Apps
            or 0x6F                         // Numpad Divide
            or 0x90                         // NumLock
            or 0xA3 or 0xA5;                // RControl, RMenu (AltGr)

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }
}
