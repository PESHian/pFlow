namespace PFlow.Core;

public enum BeforeCaret
{
    Unknown,
    NeedsGap,
    Space,
    LineBreak
}

public sealed class CaretSpacing
{
    readonly object sync = new();
    readonly HashSet<long> mismatchedWindows = [];
    long lastWindow;
    BeforeCaret state = BeforeCaret.Unknown;

    public BeforeCaret State { get { lock (sync) return state; } }

    public bool ReadsMismatched(long window)
    {
        lock (sync) return window != 0 && mismatchedWindows.Contains(window);
    }

    public void MarkReadsMismatched(long window)
    {
        if (window == 0) return;
        lock (sync) mismatchedWindows.Add(window);
    }

    public void OnWindowChanged(long window)
    {
        lock (sync) {
            if (window == lastWindow) return;
            lastWindow = window;
            state = BeforeCaret.Unknown;
        }
    }

    public void OnClick()
    {
        lock (sync) state = BeforeCaret.Unknown;
    }

    public static bool ClickInOwnWindow(int x, int y, ReadOnlySpan<WorkArea> ownVisibleWindows)
    {
        foreach (var r in ownVisibleWindows)
            if (x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height)
                return true;
        return false;
    }

    public void OnKeyDown(uint vk, bool ctrl, bool alt, bool win)
    {
        lock (sync) {
            if (IsModifierOnly(vk)) return;
            if (ctrl || alt || win) { state = BeforeCaret.Unknown; return; }
            if (vk is 0x20 or 0x09) { state = BeforeCaret.Space; return; }
            if (vk == 0x0D) { state = BeforeCaret.LineBreak; return; }
            if (IsCharacterKey(vk)) { state = BeforeCaret.NeedsGap; return; }
            state = BeforeCaret.Unknown;
        }
    }

    public void OnPasted(string pastedText, long window)
    {
        lock (sync) {
            lastWindow = window;
            if (string.IsNullOrEmpty(pastedText)) return;
            char last = pastedText[^1];
            state = last is '\n' or '\r' ? BeforeCaret.LineBreak
                : char.IsWhiteSpace(last) ? BeforeCaret.Space
                : InsertionSpacing.LeftNeedsGap(pastedText, pastedText.Length) ? BeforeCaret.NeedsGap
                : BeforeCaret.Space;
        }
    }

    static bool IsModifierOnly(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0x14 or 0x5B or 0x5C or 0x90 or 0x91 or (>= 0xA0 and <= 0xA5);

    static bool IsCharacterKey(uint vk) => vk is (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A)
        or (>= 0x60 and <= 0x6F) or (>= 0xBA and <= 0xC0) or (>= 0xDB and <= 0xDF) or 0xE2;
}
