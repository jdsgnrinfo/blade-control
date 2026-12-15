using System.Runtime.InteropServices;
using BladeControl.Core.Diagnostics;

namespace BladeControl.FnKeys;

/// <summary>
/// EXPERIMENTAL (Fn keys). A low-level keyboard hook that takes the chosen
/// letters while Fn is held, so Fn+T does not also type "t", and reports each
/// press once. It runs on its own thread with its own message loop, like
/// GameModeHook. Keys sent by software are left alone, and nothing is
/// recorded: each key is only looked at to decide whether it passes.
/// </summary>
internal sealed class FnKeyHook : IDisposable
{
    private const int WhKeyboardLowLevel = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int WmQuit = 0x0012;
    private const uint FlagInjected = 0x10;

    private readonly HashSet<int> _keys;
    private readonly Func<bool> _isFnDown;
    private readonly Action<int> _pressed;
    private readonly HashSet<int> _taken = []; // Hook thread only.
    private readonly HookProc _proc;
    private readonly Thread _thread;
    private uint _threadId;

    /// <param name="keys">The virtual keys to take while Fn is held.</param>
    /// <param name="isFnDown">Asked on the hook thread for each of those keys; must answer at once.</param>
    /// <param name="pressed">Called on the hook thread with the key, once per press: hand the work to another thread.</param>
    public FnKeyHook(IEnumerable<int> keys, Func<bool> isFnDown, Action<int> pressed)
    {
        _keys = [.. keys];
        _isFnDown = isFnDown;
        _pressed = pressed;
        _proc = OnKey;

        // Not disposed: the thread may still set it after a timed-out wait below.
        var ready = new ManualResetEventSlim();

        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            var hook = SetWindowsHookEx(WhKeyboardLowLevel, _proc, GetModuleHandle(null), 0);
            ready.Set();

            if (hook == IntPtr.Zero)
            {
                AppLog.Error($"Fn keys: the keyboard hook could not be set (error {Marshal.GetLastWin32Error()}).");
                return;
            }

            while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }

            UnhookWindowsHookEx(hook);
        })
        {
            IsBackground = true,
            Name = "Fn keys keyboard hook",
            Priority = ThreadPriority.AboveNormal
        };

        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(2));
    }

    public void Dispose()
    {
        PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    private IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<KeyboardInput>(data);
            var virtualKey = (int)key.VirtualKey;

            if ((key.Flags & FlagInjected) == 0 && _keys.Contains(virtualKey))
            {
                var down = message == WmKeyDown || message == WmSysKeyDown;

                if (down)
                {
                    // Held down, Windows repeats the key-down: taken each time, acted on once.
                    if (_isFnDown())
                    {
                        if (_taken.Add(virtualKey))
                            _pressed(virtualKey);

                        return 1;
                    }

                    // Without Fn the key always passes, even if its key-up never
                    // came (Win+L, the UAC screen), so a lost key-up cannot keep it.
                    _taken.Remove(virtualKey);
                }
                else if (_taken.Remove(virtualKey))
                {
                    // The key-up of a taken key, even if Fn was let go first.
                    return 1;
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Id;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hook, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Message message, IntPtr window, uint first, uint last);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Message message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Message message);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? module);
}
