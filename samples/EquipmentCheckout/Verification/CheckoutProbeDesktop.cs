using System.Runtime.InteropServices;
using System.Text;

namespace EquipmentCheckout.Verification;

internal static class CheckoutProbeDesktop
{
    internal static bool IsPrivate()
    {
        var name = new StringBuilder(128);
        return GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, name.Capacity * sizeof(char), out _) &&
            name.ToString().StartsWith("WXSG.Checkout.", StringComparison.Ordinal);
    }

    internal static void ResetPrivateKeyState()
    {
        // A private desktop can inherit a held modifier but never receives
        // its key-up. Initialize only this verifier thread's key-state table.
        if (IsPrivate() && !SetKeyboardState(new byte[256]))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKeyboardState([In] byte[] keys);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int size, out int required);
}
