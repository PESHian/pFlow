namespace PFlow.Windows;

// Kept portable so pipeline tests run the real startup preference load and clear path on Linux.
internal sealed partial class Program
{
    internal static StateStore LoadStartupStore(string directory, LocalTextModel textModel)
    {
        var loaded = new StateStore(directory);
        if (TemplateAvailability.ClearUnavailableSaved(loaded.Preferences, textModel.Availability(loaded.Preferences)))
            try { loaded.SavePreferences(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return loaded;
    }
}
