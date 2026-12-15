using System.Runtime.InteropServices;

namespace BladeControl.Core.Platform;

/// <summary>
/// Turns a Precision Touchpad off or on through Windows' own toggle key,
/// Ctrl+Win+F24: the one a laptop's touchpad key sends. Windows switches the
/// same setting as Settings, Bluetooth &amp; devices, Touchpad, so the two
/// stay in step, and no administrator rights are needed.
/// </summary>
internal static class WindowsTouchpad
{
    private const uint InputKeyboard = 1;
    private const uint KeyUp = 0x0002;
    private const ushort KeyShift = 0x10;
    private const ushort KeyControl = 0x11;
    private const ushort KeyWindows = 0x5B;
    private const ushort KeyF24 = 0x87;

    /// <summary>Sends the toggle key. False when Windows did not take all of it (for example, a program running as administrator has the focus).</summary>
    public static bool Toggle()
    {
        // The shortcut that calls this is pressed with Ctrl and Shift still held.
        // Ctrl+Shift+Win+F24 is not the toggle, so Shift is let go first. Keys
        // held before are held again after, so pressing the shortcut twice
        // without letting go still works.
        var shiftHeld = IsDown(KeyShift);
        var controlHeld = IsDown(KeyControl);
        var keys = new List<Input>();

        if (shiftHeld)
            keys.Add(Key(KeyShift, up: true));

        if (!controlHeld)
            keys.Add(Key(KeyControl, up: false));

        keys.Add(Key(KeyWindows, up: false));
        keys.Add(Key(KeyF24, up: false));
        keys.Add(Key(KeyF24, up: true));
        keys.Add(Key(KeyWindows, up: true));

        if (!controlHeld)
            keys.Add(Key(KeyControl, up: true));

        if (shiftHeld)
            keys.Add(Key(KeyShift, up: false));

        return SendInput((uint)keys.Count, [.. keys], Marshal.SizeOf<Input>()) == keys.Count;
    }

    private static bool IsDown(ushort key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static Input Key(ushort key, bool up) =>
        new() { Type = InputKeyboard, Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = key, Flags = up ? KeyUp : 0 } } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    // Windows' INPUT union: the mouse member is the largest, and it sets the size Windows checks.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
