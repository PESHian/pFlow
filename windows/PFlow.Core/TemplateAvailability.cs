namespace PFlow.Core;

public readonly record struct TextModelAvailability(bool Supported, bool FilesPresent, bool Enabled)
{
    public bool Ready => Supported && FilesPresent && Enabled;
}

public enum TemplateTakeOutcome
{
    None,
    Succeeded,
    SpokenDidNotRun,
    SavedReadyFailed,
    SavedUnavailable
}

/// One shared rule (plan Settings item 7) for whether a template can be chosen,
/// clearing an unusable saved choice, deciding a take's outcome, and gating notices.
public static class TemplateAvailability
{
    public const string DidNotRunNotice = "The template did not run. Plain dictation was used instead.";

    public static bool CanChoose(DictationTemplate? template, TextModelAvailability model) =>
        template == null || !template.NeedsAI || model.Ready;

    public static string? UnavailableReason(DictationTemplate? template, TextModelAvailability model)
    {
        if (CanChoose(template, model)) return null;
        if (!model.Supported) return "The local text model is not supported on this computer.";
        if (!model.FilesPresent) return "Download the local text model in Settings to use this template.";
        return "Turn on \"Use AI on this PC to sort reports and fix spellings\" in Settings to use this template.";
    }

    /// Maps a take's template inputs to the outcome the notice gate evaluates (item 7c).
    public static TemplateTakeOutcome Outcome(DictationTemplate? template, TextModelAvailability model, bool spoken, bool modelSucceeded)
    {
        if (template == null) return TemplateTakeOutcome.None;
        if (!template.NeedsAI) return TemplateTakeOutcome.Succeeded;
        if (!CanChoose(template, model)) return spoken ? TemplateTakeOutcome.SpokenDidNotRun : TemplateTakeOutcome.SavedUnavailable;
        if (modelSucceeded) return TemplateTakeOutcome.Succeeded;
        return spoken ? TemplateTakeOutcome.SpokenDidNotRun : TemplateTakeOutcome.SavedReadyFailed;
    }

    /// Clears a saved template that cannot run now to Plain dictation. Returns true when cleared.
    public static bool ClearUnavailableSaved(Preferences preferences, TextModelAvailability model)
    {
        if (!preferences.ActiveTemplateId.HasValue) return false;
        var saved = preferences.Templates.FirstOrDefault(t => t.Id == preferences.ActiveTemplateId.Value);
        if (saved != null && CanChoose(saved, model)) return false;
        preferences.ActiveTemplateId = null;
        return true;
    }
}

/// Process-lifetime gate for Settings item 7c: a ready-model failure on a saved template
/// shows once, then stays quiet until a template take succeeds or pFlow restarts.
public sealed class TemplateNoticeGate
{
    readonly object sync = new();
    bool savedFailureNotified;

    public string? TakeNotice(TemplateTakeOutcome outcome, bool delivered)
    {
        lock (sync) {
            if (outcome == TemplateTakeOutcome.Succeeded) {
                savedFailureNotified = false;
                return null;
            }
            if (!delivered) return null;
            return outcome switch {
                TemplateTakeOutcome.SpokenDidNotRun => TemplateAvailability.DidNotRunNotice,
                TemplateTakeOutcome.SavedReadyFailed => NotifySavedFailureOnce(),
                _ => null
            };
        }
    }

    string? NotifySavedFailureOnce()
    {
        if (savedFailureNotified) return null;
        savedFailureNotified = true;
        return TemplateAvailability.DidNotRunNotice;
    }
}
