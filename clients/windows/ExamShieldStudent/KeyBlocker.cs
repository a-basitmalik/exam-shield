using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExamShield.Student;

/// <summary>Low-level keyboard hook: blocks Windows key, Alt+Tab, Alt+Esc, Ctrl+Esc, Alt+F4, F11 while the lock is on.
/// Ctrl+Alt+Del is handled by the operating system and cannot be intercepted here; use the Windows policies project for that.</summary>
internal sealed class KeyBlocker : IDisposable
{
    private const int WhKeyboardLl = 13, WmKeyDown = 0x100, WmSysKeyDown = 0x104;
    private const int VkTab = 0x09, VkEscape = 0x1B, VkF4 = 0x73, VkF11 = 0x7A, VkLWin = 0x5B, VkRWin = 0x5C, VkApps = 0x5D;
    private delegate nint HookProc(int code, nint wParam, nint lParam);
    private readonly HookProc proc;
    private nint hook;
    public Func<bool> AllowAltF4 { get; set; } = () => false;

    public KeyBlocker()
    {
        proc = Callback;
        using var module = Process.GetCurrentProcess().MainModule!;
        hook = SetWindowsHookEx(WhKeyboardLl, proc, GetModuleHandle(module.ModuleName), 0);
    }

    private nint Callback(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (wParam == WmKeyDown || wParam == WmSysKeyDown))
        {
            var vk = Marshal.ReadInt32(lParam);
            var alt = (GetAsyncKeyState(0x12) & 0x8000) != 0;
            var ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
            var shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
            if (vk is VkLWin or VkRWin or VkApps or VkF11) return 1;
            if (alt && vk is VkTab or VkEscape) return 1;
            if (ctrl && vk == VkEscape) return 1;
            if (ctrl && shift && vk == VkEscape) return 1;          // Task Manager shortcut
            if (alt && vk == VkF4) return 1;
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    public void Dispose() { if (hook != 0) { UnhookWindowsHookEx(hook); hook = 0; } }

    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc fn, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
