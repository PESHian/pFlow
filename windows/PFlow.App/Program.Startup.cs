namespace PFlow.Windows;

// Kept portable so pipeline tests run the real startup preference load and clear path on Linux.
internal sealed partial class Program
{
    internal static StateStore LoadStartupStore(string directory, LocalTextModel textModel)
    {
        bool fresh = !Directory.Exists(directory) && !File.Exists(Path.Combine(AppContext.BaseDirectory, "previous-install.txt"));
        var loaded = new StateStore(directory);
        var prefs = loaded.Preferences;
        bool save = TemplateAvailability.ClearUnavailableSaved(prefs, textModel.Availability(prefs));
        if (fresh) { prefs.SpeechListener = SpeechListeners.Base; save = true; }
        // Older Windows builds wrote Off even when the person never chose a mode.
        if (!prefs.WindowsLiveWordsMigrated) {
            if (loaded.LoadedLiveTextOff) prefs.LiveTextMode = LiveTextModes.Show;
            prefs.WindowsLiveWordsMigrated = true;
            save = true;
        }
        if (save)
            try { loaded.SavePreferences(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return loaded;
    }
}
