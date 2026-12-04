using System.Windows.Automation;

namespace PFlow.Windows;

internal static class StandInField
{
    // Document Value is Chromium's page address. Consume it only for the rule: never retain or log it.
    internal static bool Is(AutomationElement field, IntPtr window)
    {
        try {
            var current = field.Current;
            Native.GetWindowThreadProcessId(window, out uint pid);
            using var process = Process.GetProcessById((int)pid);
            if (current.FrameworkId != "Chrome" || current.ControlType != ControlType.Edit
                || !current.IsEnabled || !current.IsKeyboardFocusable || current.IsPassword
                || !(process.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase) || process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase))) return false;
            if (!field.TryGetCurrentPattern(TextPattern.Pattern, out var text)
                || ((TextPattern)text).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true) return false;
            var pages = new List<string?>(); int seen = 0;
            var walker = TreeWalker.RawViewWalker;
            for (AutomationElement? node = field; node != null && pages.Count < 2; node = walker.GetParent(node)) {
                if (node.Current.ControlType == ControlType.Document)
                    pages.Add(node.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ? ((ValuePattern)value).Current.Value : null);
                if (++seen >= 8) break;
            }
            return StandInEditor.Matches(pages);
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException) { return false; }
    }
}
