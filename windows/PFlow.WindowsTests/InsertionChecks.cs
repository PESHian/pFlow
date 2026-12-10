using PFlow.Core;
using PFlow.Windows;

internal static partial class Program
{
    static void NativeInsertion()
    {
        var tracker = new CaretSpacing();
        var first = InsertionSpacing.PrepareForDelivery("Morgan checked the blue bicycle.", null, null, null, tracker.State);
        Check("first unreadable take adds sentence trailing space", first.Text == "Morgan checked the blue bicycle. ");
        tracker.OnPasted(first.Text, 1);
        var second = InsertionSpacing.PrepareForDelivery("Alex checked the red helmet.", null, null, null, tracker.State);
        Check("second unreadable take avoids double space", second.Text == "Alex checked the red helmet. ");
        var readable = new FieldState(1, 1, "fixture", "Before. After.", 8, 0);
        var mid = InsertionSpacing.PrepareForDelivery("Morgan arrived.", null, readable, null, BeforeCaret.Unknown);
        Check("readable middle insertion spaces cleanly", mid.Text == "Morgan arrived. ");
    }
}
