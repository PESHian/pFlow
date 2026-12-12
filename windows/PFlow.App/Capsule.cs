using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PFlow.Windows;

internal sealed class Capsule : Window
{
    readonly Border shell;
    readonly WaveView wave;
    readonly Button record;
    readonly MenuItem cancelItem;
    readonly StateStore store;
    bool rendering;
    long lastFrame;
    internal bool Animating => rendering;
    Native.PointerPoint dragStart;
    Native.WindowBounds dragBounds;
    bool dragReady, dragging, canToggle = true;
    public event Action? OpenSettings;
    public event Action? Cancel;
    public event Action? ToggleRecording;
    public event Action? OpenHistory;
    public Func<double>? AudioLevel;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    /// The Mac's capsule (W1, RecordingHUDView.capsuleSize): 70 x 22 DIP, fully round, its 1 px outline inside that.
    internal const double CapsuleWidth = Waveform.CapsuleWidth, CapsuleHeight = Waveform.CapsuleHeight, OutlineOpacity = Waveform.OutlineOpacity;
    /// The waveform box, 46 x 14 DIP, centred inside the outline.
    internal static readonly Thickness WavePadding = new((CapsuleWidth - 2 - Waveform.BoxWidth) / 2, (CapsuleHeight - 2 - Waveform.BoxHeight) / 2, (CapsuleWidth - 2 - Waveform.BoxWidth) / 2, (CapsuleHeight - 2 - Waveform.BoxHeight) / 2);
    /// Windows' "Transparency effects" (Personalize EnableTransparency; on unless it says 0) and "Animation effects"
    /// (SystemParameters.ClientAreaAnimation, as LivePreview reads it), read each time the capsule shows. Tests replace them.
    internal static Func<bool> TransparencyEffects = TransparencyOn, AnimationEffects = () => SystemParameters.ClientAreaAnimation;
    internal Border Shell => shell;
    internal WaveView Wave => wave;
    public Capsule(StateStore store)
    {
        this.store = store; Width = CapsuleWidth; Height = CapsuleHeight; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        shell = new Border { CornerRadius = new CornerRadius(CapsuleHeight / 2), BorderThickness = new Thickness(1), Padding = new Thickness(0) };
        wave = new WaveView { IsHitTestVisible = false };
        var template = new ControlTemplate(typeof(Button));
        var surface = new FrameworkElementFactory(typeof(Border)); surface.SetValue(Border.BackgroundProperty, Brushes.Transparent); surface.SetValue(Border.PaddingProperty, new Thickness(WavePadding.Left, WavePadding.Top, WavePadding.Right, WavePadding.Bottom));
        surface.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter))); template.VisualTree = surface;
        record = new Button { Content = wave, Focusable = false, IsTabStop = false, Template = template, Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        record.Click += (_, _) => { if (canToggle && !dragging) ToggleRecording?.Invoke(); };
        record.PreviewMouseLeftButtonDown += (_, _) => {
            dragging = false;
            dragReady = Native.GetPhysicalCursorPos(out dragStart) && Native.GetWindowRect(Handle, out dragBounds);
        };
        record.PreviewMouseMove += (_, e) => {
            if (e.LeftButton != MouseButtonState.Pressed || !dragReady || !Native.GetPhysicalCursorPos(out var point)) return;
            int dx = point.X - dragStart.X, dy = point.Y - dragStart.Y; var dpi = VisualTreeHelper.GetDpi(this);
            if (!dragging && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance * dpi.DpiScaleX && Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance * dpi.DpiScaleY) return;
            dragging = true;
            // Move in physical pixels without activating the overlay or changing its size/z-order.
            Native.SetWindowPos(Handle, IntPtr.Zero, dragBounds.Left + dx, dragBounds.Top + dy, 0, 0, 0x15);
            e.Handled = true;
        };
        record.PreviewMouseLeftButtonUp += (_, _) => {
            dragReady = false;
            if (dragging) Place(true);
        };
        record.LostMouseCapture += (_, _) => { if (dragReady && dragging) Place(true); dragReady = false; };
        shell.Child = record; Content = shell;
        var menu = new ContextMenu(); var settings = new MenuItem { Header = "Settings" }; settings.Click += (_, _) => OpenSettings?.Invoke(); menu.Items.Add(settings);
        var history = new MenuItem { Header = "History" }; history.Click += (_, _) => OpenHistory?.Invoke(); menu.Items.Add(history);
        var center = new MenuItem { Header = "Center at bottom" }; center.Click += (_, _) => ResetPosition(); menu.Items.Add(center);
        cancelItem = new MenuItem { Header = "Cancel recording", Visibility = Visibility.Collapsed }; cancelItem.Click += (_, _) => Cancel?.Invoke(); menu.Items.Add(cancelItem); ContextMenu = menu;
        SourceInitialized += (_, _) => {
            Native.SetWindowLongPtr(Handle, -20, (IntPtr)(Native.GetWindowLongPtr(Handle, -20).ToInt64() | 0x08000000 | 0x80));
            HwndSource.FromHwnd(Handle)?.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) => { if (msg is 0x21 or 0x24B) { handled = true; return (IntPtr)3; } if ((msg == 0x2E0 || msg == 0x7E) && !dragReady && IsVisible) Dispatcher.BeginInvoke(new Action(() => Place())); return IntPtr.Zero; });
        };
        Loaded += (_, _) => Place();
        IsVisibleChanged += (_, _) => SyncAnimation();
        ApplyTheme(); Set(Phase.Idle);
    }
    internal void ResetPosition()
    {
        store.Preferences.CapsuleX = store.Preferences.CapsuleY = -1; store.Preferences.CapsulePositionVersion = 0; store.SavePreferences(); Place();
    }
    void Place(bool dragged = false)
    {
        if (Handle == IntPtr.Zero || !Native.GetWindowRect(Handle, out var bounds)) return;
        var screens = System.Windows.Forms.Screen.AllScreens;
        var preferred = System.Windows.Forms.Screen.FromHandle(Native.GetForegroundWindow());
        bool saved = dragged || store.Preferences.CapsulePositionVersion == 1 || store.Preferences.CapsuleX != -1 || store.Preferences.CapsuleY != -1;
        bool migrate = saved && !dragged && store.Preferences.CapsulePositionVersion == 0;
        if (migrate) { Left = store.Preferences.CapsuleX; Top = store.Preferences.CapsuleY; Native.GetWindowRect(Handle, out bounds); }
        double? x = saved ? dragged || migrate ? bounds.Left : store.Preferences.CapsuleX : null;
        double? y = saved ? dragged || migrate ? bounds.Top : store.Preferences.CapsuleY : null;
        var point = CapsulePlacement.Place(screens.Select(screen => new WorkArea(screen.WorkingArea.X, screen.WorkingArea.Y, screen.WorkingArea.Width, screen.WorkingArea.Height)).ToArray(),
            Array.FindIndex(screens, screen => screen.DeviceName == preferred.DeviceName), bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, x, y);
        Native.SetWindowPos(Handle, IntPtr.Zero, (int)Math.Round(point.X), (int)Math.Round(point.Y), 0, 0, 0x15);
        if (dragged || migrate) { store.Preferences.CapsuleX = point.X; store.Preferences.CapsuleY = point.Y; store.Preferences.CapsulePositionVersion = 1; store.SavePreferences(); }
    }
    void SyncAnimation()
    {
        // With Windows' animations off the sweep rests, so processing needs no frames at all.
        bool animate = IsVisible && (wave.Active || wave.Processing && wave.Animate);
        if (animate == rendering) return;
        rendering = animate;
        if (animate) { lastFrame = Stopwatch.GetTimestamp(); CompositionTarget.Rendering += Frame; }
        else CompositionTarget.Rendering -= Frame;
    }
    void Frame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp(); double seconds = Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds; lastFrame = now;
        wave.Advance(AudioLevel?.Invoke() ?? 0, store.Preferences.Waveform, seconds);
    }
    /// The same look in every theme and phase: the fill (Waveform.CapsuleFill), a 1 px outline in the person's palette at
    /// 65% as the Mac draws it, and the waveform in the palette, both lifted when a colour is too dark for the dark
    /// capsule (PeshTheme.OnBlack; never white).
    public void ApplyTheme()
    {
        Refill();
        var outline = PeshTheme.OnBlack(PeshTheme.Gradient(store.Preferences)); outline.Opacity = OutlineOpacity; shell.BorderBrush = outline;
        wave.Color = PeshTheme.OnBlack(PeshTheme.Gradient(store.Preferences));
    }
    /// The fill for Windows' "Transparency effects" right now; the brush is kept while the colour stays the same.
    void Refill()
    {
        var (a, r, g, b) = Waveform.CapsuleFill(TransparencyEffects()); var fill = Color.FromArgb(a, r, g, b);
        if (shell.Background is not SolidColorBrush current || current.Color != fill) shell.Background = new SolidColorBrush(fill);
    }
    static bool TransparencyOn()
    {
        try {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is not int on || on != 0;
        } catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return true; }
    }
    internal void Reveal() { Refill(); Show(); Place(); Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Place())); SyncAnimation(); }
    void HideControl() { Hide(); SyncAnimation(); }
    public void Set(Phase phase, string? detail = null)
    {
        bool wasActive = wave.Active;
        wave.Active = phase is Phase.Recording or Phase.Continuous;
        if (wave.Active && !wasActive) wave.Reset();
        wave.Processing = phase is Phase.Processing or Phase.Inserting;
        wave.Animate = AnimationEffects();
        // The Mac's sweep has no shadow; both waveform styles do.
        wave.Effect = wave.Processing ? null : wave.Shadow;
        wave.InvalidateVisual();
        canToggle = !wave.Active && !wave.Processing;
        cancelItem.Visibility = TakeControls.CanCancel(phase) ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(this, "pFlow " + phase);
        System.Windows.Automation.AutomationProperties.SetHelpText(this, detail ?? phase.ToString());
        System.Windows.Automation.AutomationProperties.SetName(record, wave.Processing ? "Processing" : wave.Active ? "Recording" : "Start recording");
        if (wave.Active || wave.Processing) Reveal(); else HideControl();
    }
    protected override void OnClosed(EventArgs e) { CompositionTarget.Rendering -= Frame; rendering = false; base.OnClosed(e); }
}
internal sealed class WaveView : PeshDrawing
{
    internal readonly WaveMotion Motion = new();
    internal long Frames { get; private set; }
    public Brush Color { get => Ink; set => Ink = value; }
    public bool Active, Processing;
    /// Windows' "Animation effects": off, the sweep rests in the middle.
    public bool Animate = true;
    internal readonly System.Windows.Media.Effects.DropShadowEffect Shadow = WaveformDrawing.Shadow();
    double sweepSeconds;
    string style = "wave";
    public void Reset() { Motion.Reset(); sweepSeconds = 0; InvalidateVisual(); }
    public void Advance(double level, string style, double seconds)
    {
        Frames++; Motion.Advance(Active ? level : 0, seconds); this.style = style; sweepSeconds += Math.Clamp(seconds, 0, .25); InvalidateVisual();
    }
    /// The Mac's capsule drawing (W1): the processing sweep, or the newest levels that fit the box in the person's
    /// style, by the routine the Settings picker uses (WaveformDrawing).
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var ink = CanvasInk(ActualWidth, ActualHeight);
        if (Processing) { WaveformDrawing.Sweep(dc, ActualWidth, ActualHeight, Waveform.SweepAngle(sweepSeconds, Animate), ink); return; }
        WaveformDrawing.Draw(dc, style, Waveform.Fit(Motion.Levels(), ActualWidth), ActualWidth, ActualHeight, ink);
    }
}
