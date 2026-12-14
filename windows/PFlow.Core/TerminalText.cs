using System.Text;

namespace PFlow.Core;

public enum TerminalDraft { Off, Preview, Mark }

public static class TerminalText
{
    public const int MaxBytes = 38;
    public static TerminalDraft Draft(bool live, bool qualified, bool guard, bool password, bool remote, bool blocked, bool key) =>
        !live || password || remote ? TerminalDraft.Off :
        qualified && guard && !blocked && key ? TerminalDraft.Mark : TerminalDraft.Preview;

    public static bool CanPaste(bool key, bool password, bool remote, bool blocked, bool canceled, LiveReleaseClear clear) =>
        key && !password && !remote && !blocked && !canceled && ClearConfirmed(clear);

    public static bool ClearConfirmed(LiveReleaseClear clear) =>
        !clear.RefuseComposing && !clear.Leftover &&
        (clear.UpdatesSent == 0 || clear.Cleared);

    public static (string Text, int Cut) Mark(string full, int previousCut) =>
        LiveCursorState.Shown(Line(full), previousCut, MaxBytes);

    public static string? Payload(string text)
    {
        string line = Line(text);
        return string.IsNullOrWhiteSpace(line) ? null : line;
    }

    // No terminal control strings, including their parameters. Treat CRLF as one break.
    static string Line(string text)
    {
        var line = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (c == '\u001b') {
                if (++i == text.Length) break;
                if (text[i] is < '@' or > '_') continue;
                c = (char)(text[i] + 0x40);
            }
            if (c == '\u009b') {
                while (++i < text.Length && text[i] is < '@' or > '~') { }
            } else if (c is '\u0090' or '\u0098' or '\u009d' or '\u009e' or '\u009f') {
                while (++i < text.Length && text[i] is not ('\a' or '\u009c')) {
                    if (text[i] == '\u001b' && i + 1 < text.Length && text[i+1] == '\\') { i++; break; }
                }
            } else if (c is '\r' or '\n' or '\t' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029') {
                if (c == '\r' && i + 1 < text.Length && text[i+1] == '\n') i++;
                line.Append(' ');
            } else if (!char.IsControl(c)) line.Append(c);
        }
        return line.ToString();
    }
}
