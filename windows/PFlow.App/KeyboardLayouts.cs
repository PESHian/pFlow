namespace PFlow.Windows;

/// Asks Windows whether a keyboard layout loaded for this person types with Right Alt (AltGr). Only the probe lives
/// here; the decision about Right Alt is Core's (ActivationKeys.Refusal). In each layout from GetKeyboardLayoutList,
/// Ctrl+Alt with a letter, digit or punctuation key that gives a character or a dead key means AltGr (ToUnicodeEx with
/// flag 4 leaves the keyboard state, dead keys included, as it was).
internal static class KeyboardLayouts
{
    static readonly uint[] Typing = Enumerable.Range(0x30, 10).Concat(Enumerable.Range(0x41, 26)).Concat(Enumerable.Range(0xBA, 7))
        .Concat(Enumerable.Range(0xDB, 5)).Append(0xE2).Select(key => (uint)key).ToArray();

    internal static bool HasAltGr()
    {
        int count = GetKeyboardLayoutList(0, null);
        if (count <= 0) return false;
        var layouts = new IntPtr[count];
        count = Math.Min(GetKeyboardLayoutList(count, layouts), count);
        var state = new byte[256];
        foreach (int key in new[] { 0x11, 0x12, 0xA2, 0xA5 }) state[key] = 0x80;
        var text = new char[8];
        for (int i = 0; i < count; i++)
            foreach (uint key in Typing) {
                uint scan = MapVirtualKeyEx(key, 0, layouts[i]);
                if (scan == 0) continue;
                int made = ToUnicodeEx(key, scan, state, text, text.Length, 4, layouts[i]);
                if (made < 0 || made > 0 && text[0] >= ' ') return true;
            }
        return false;
    }

    [DllImport("user32.dll")] static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[]? layouts);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyEx(uint code, uint type, IntPtr layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicodeEx(uint key, uint scan, byte[] state, [Out] char[] text, int size, uint flags, IntPtr layout);
}
