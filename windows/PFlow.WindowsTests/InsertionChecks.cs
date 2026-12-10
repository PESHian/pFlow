using PFlow.Core;
using PFlow.Windows;

internal static partial class Program
{
    static void NativeInsertion()
    {
        var tracker = new CaretSpacing();
        var (first, _) = InsertionSpacing.PrepareForDelivery("Morgan checked the blue bicycle.", null, null, null, tracker.State);
        Check("first unreadable take adds sentence trailing space", first == "Morgan checked the blue bicycle. ");
        tracker.OnPasted(first, 1);
        var (second, _) = InsertionSpacing.PrepareForDelivery("Alex checked the red helmet.", null, null, null, tracker.State);
        Check("second unreadable take avoids double space", second == "Alex checked the red helmet. ");
        var readable = new FieldState(1, 1, "fixture", "Before. After.", 8, 0);
        var (mid, _) = InsertionSpacing.PrepareForDelivery("Morgan arrived.", null, readable, null, BeforeCaret.Unknown);
        Check("readable middle insertion spaces cleanly", mid == "Morgan arrived. ");
    }
}
