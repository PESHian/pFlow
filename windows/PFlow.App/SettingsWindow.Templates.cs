namespace PFlow.Windows;

// Kept portable so pipeline tests run the real Settings load, switch-off, and template choice paths on Linux.
internal sealed partial class SettingsWindow
{
    internal static bool OnSettingsLoad(StateStore store, LocalTextModel textModel)
    {
        if (!TemplateAvailability.ClearUnavailableSaved(store.Preferences, textModel.Availability(store.Preferences)))
            return false;
        try { store.SavePreferences(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return true;
    }

    internal static void OnUseLocalAIChanged(StateStore store, LocalTextModel textModel, bool enabled)
    {
        store.Preferences.UseLocalAI = enabled;
        TemplateAvailability.ClearUnavailableSaved(store.Preferences, textModel.Availability(store.Preferences));
    }

    internal static bool OnTemplateChoiceSelected(StateStore store, LocalTextModel textModel, DictationTemplate? template)
    {
        if (!TemplateAvailability.CanChoose(template, textModel.Availability(store.Preferences))) return false;
        store.Preferences.ActiveTemplateId = template?.Id;
        return true;
    }
}
