using PFlow.Core;
using PFlow.Windows;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

internal static partial class Program
{
    /// The capsule (W1): the Mac's 70 x 22 with its 46 x 14 waveform box, #121212 at 86% (solid #2B2B2A with Windows'
    /// transparency effects off), a 1 px outline in the palette at 65%, Wave and Lines drawn by the Appearance picker's
    /// routine, the sweep resting in the middle with Windows' animations off, the same size and look in every phase, never
    /// activating. PFLOW_SHOTS=<folder> writes capsule-{theme}-{palette}-{phase}.png to look at.
    static void NativeCapsule()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        CapsuleRenders();
        NativeAppearancePicker();
        string? shots = Environment.GetEnvironmentVariable("PFLOW_SHOTS");
        foreach (string theme in new[] { "dark", "light" }) foreach (var (palette, accent) in new[] { ("pesh", "FF9DC4"), ("aurora", "4EE5B3"), ("solar", "FFBB66"), ("custom", "3366FF"), ("custom", "101010") }) {
            string root = Path.Combine(Path.GetTempPath(), "pflow-capsule-fictional-" + Guid.NewGuid().ToString("N"));
            var store = new StateStore(root); store.Preferences.Theme = theme; store.Preferences.Palette = palette; store.Preferences.Accent = accent; store.Preferences.CustomAccent = accent;
            var capsule = new Capsule(store); string tag = $"{theme}/{palette}-{accent} ";
            try {
                capsule.Set(Phase.Recording); capsule.UpdateLayout(); Drain();
                long style = Native.GetWindowLongPtr(new WindowInteropHelper(capsule).Handle, -20).ToInt64();
                Check(tag + "capsule never activates and stays off the taskbar", (style & 0x08000080) == 0x08000080 && !capsule.ShowActivated && !capsule.IsActive && !capsule.ShowInTaskbar && capsule.Topmost && capsule.IsVisible);
                var shell = capsule.Shell;
                Check(tag + "capsule is the Mac's 70 x 22 DIP, fully round, with a 1 px outline", capsule.Width == 70 && capsule.Height == 22 && capsule.ActualWidth == 70 && capsule.ActualHeight == 22
                    && shell.ActualWidth == 70 && shell.ActualHeight == 22 && shell.CornerRadius == new CornerRadius(11) && shell.BorderThickness == new Thickness(1));
                var screenSize = new WindowInteropHelper(capsule).Handle is var hwnd && Native.GetWindowRect(hwnd, out var bounds) ? (bounds.Right - bounds.Left, bounds.Bottom - bounds.Top) : (0, 0);
                var dpiScale = VisualTreeHelper.GetDpi(capsule);
                Check(tag + $"on screen the capsule window is 70 x 22 DIP ({screenSize.Item1} x {screenSize.Item2} px at {dpiScale.PixelsPerDip * 100:F0}%)",
                    Math.Abs(screenSize.Item1 - 70 * dpiScale.DpiScaleX) <= 1 && Math.Abs(screenSize.Item2 - 22 * dpiScale.DpiScaleY) <= 1);
                var saved = Capsule.TransparencyEffects;
                try {
                    Capsule.TransparencyEffects = () => true; capsule.Set(Phase.Idle); capsule.Set(Phase.Recording); Drain();
                    Check(tag + "with transparency effects the fill is #121212 at 86%, no blur or effect", shell.Background is SolidColorBrush { Color: { A: 220, R: 0x12, G: 0x12, B: 0x12 }, Opacity: 1 } && shell.Effect == null && capsule.AllowsTransparency);
                    Capsule.TransparencyEffects = () => false; capsule.Set(Phase.Idle); capsule.Set(Phase.Recording); Drain();
                    Check(tag + "with transparency effects off the fill is solid #2B2B2A", shell.Background is SolidColorBrush { Color: { A: 255, R: 0x2B, G: 0x2B, B: 0x2A }, Opacity: 1 });
                } finally { Capsule.TransparencyEffects = saved; capsule.Set(Phase.Idle); capsule.Set(Phase.Recording); Drain(); }
                var palette0 = PeshTheme.Gradient(store.Preferences) switch { SolidColorBrush s => [s.Color], LinearGradientBrush g => g.GradientStops.Select(x => x.Color).ToList(), _ => new List<Color>() };
                Check(tag + "the outline is the palette, lifted to read on the dark capsule where needed, at 65%", shell.BorderBrush is LinearGradientBrush outline && Math.Abs(outline.Opacity - .65) < 1e-9
                    && outline.GradientStops.Select(x => x.Color).SequenceEqual(palette0.Select(PeshTheme.OnBlack)) && outline.GradientStops.All(x => PeshTheme.Luminance(x.Color) >= PeshTheme.MinimumLuminanceOnBlack));
                var inkColors = capsule.Wave.Color switch { SolidColorBrush s => [s.Color], LinearGradientBrush g => g.GradientStops.Select(x => x.Color).ToList(), _ => new List<Color>() };
                Check(tag + "every waveform colour reads on black", inkColors.Count > 0 && inkColors.All(c => PeshTheme.Luminance(c) >= PeshTheme.MinimumLuminanceOnBlack));
                Check(tag + "the waveform box is 46 x 14, centred inside the outline", capsule.Wave.ActualWidth == 46 && capsule.Wave.ActualHeight == 14 && capsule.Wave.TranslatePoint(new Point(0, 0), capsule) is var corner && Math.Abs(corner.X - 12) < .01 && Math.Abs(corner.Y - 4) < .01);
                if (palette == "pesh" || accent == "3366FF") {
                    // Inked columns of the box at 4x (alpha over 100: the drawing, not its 25% shadow).
                    int[] Columns(string waveform, double level, bool animate = true) {
                        var savedAnimation = Capsule.AnimationEffects; Capsule.AnimationEffects = () => animate;
                        try {
                            store.Preferences.Waveform = waveform; capsule.Set(Phase.Idle); capsule.Set(level < 0 ? Phase.Processing : Phase.Recording);
                            for (int i = 0; i < 40; i++) capsule.Wave.Advance(Math.Max(0, level) * (.15 + .85 * Math.Pow(Math.Abs(Math.Sin(i / 2.1)), 2)), waveform, 1 / 30.0);
                            if (level < 0) capsule.Wave.Reset();
                            capsule.UpdateLayout(); Drain();
                            var wave = capsule.Wave; var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(46 * 4, 14 * 4, 96 * 4, 96 * 4, PixelFormats.Pbgra32); bitmap.Render(wave);
                            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4]; bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                            return Enumerable.Range(0, bitmap.PixelWidth).Select(x => Enumerable.Range(0, bitmap.PixelHeight).Count(y => pixels[(y * bitmap.PixelWidth + x) * 4 + 3] > 100)).ToArray();
                        } finally { Capsule.AnimationEffects = savedAnimation; }
                    }
                    List<(int Start, int Width, int Tallest)> Runs(int[] columns) {
                        var runs = new List<(int, int, int)>(); int start = -1, tallest = 0;
                        for (int x = 0; x <= columns.Length; x++) {
                            int column = x < columns.Length ? columns[x] : 0;
                            if (column > 0) { if (start < 0) start = x; tallest = Math.Max(tallest, column); } else if (start >= 0) { runs.Add((start, x - start, tallest)); start = -1; tallest = 0; }
                        }
                        return runs;
                    }
                    var lines = Runs(Columns("lines", .8)); var quiet = Runs(Columns("lines", .01)); var wave = Runs(Columns("wave", .8));
                    bool shadowed = capsule.Wave.Effect is DropShadowEffect { Opacity: .25, ShadowDepth: 1, Direction: 270, BlurRadius: 4.5 };
                    Console.WriteLine($"{tag}4x runs (start/width/tallest): lines [{string.Join(",", lines)}] quiet [{string.Join(",", quiet)}] wave [{string.Join(",", wave)}]");
                    var bars = Waveform.Bars(new double[12], 46, 14);
                    Check(tag + "Lines are the Mac's 12 bars, 2 DIP wide at their places; loud speech makes some tall",
                        lines.Count == 12 && lines.Zip(bars).All(pair => Math.Abs(pair.First.Start - pair.Second.X * 4) <= 1.5 && Math.Abs(pair.First.Width - 8) <= 2) && lines.Max(r => r.Tallest) >= 24 && lines.Min(r => r.Tallest) < lines.Max(r => r.Tallest));
                    Check(tag + "Lines in silence are 12 dots, none taller than 1.2 DIP", quiet.Count == 12 && quiet.All(r => r.Tallest <= 6));
                    Check(tag + "Wave is one connected envelope across the box", wave.Count == 1 && wave[0].Width >= 46 * 4 - 4 && wave[0].Tallest >= 24);
                    var resting = Runs(Columns("wave", -1, animate: false)); bool restingFrames = capsule.Animating, sweepShadow = capsule.Wave.Effect != null;
                    var moving = Runs(Columns("wave", -1, animate: true)); bool movingFrames = capsule.Animating;
                    Check(tag + "both styles carry the Mac's shadow; the sweep does not", shadowed && !sweepShadow);
                    Console.WriteLine($"{tag}sweep runs: resting [{string.Join(",", resting)}] moving from rest [{string.Join(",", moving)}]");
                    Check(tag + "with Windows' animations off the sweep rests in the middle and needs no frames",
                        resting.Count == 1 && Math.Abs(resting[0].Start + resting[0].Width / 2.0 - 92) <= 3 && Math.Abs(resting[0].Width - (46 * .32 + 2) * 4) <= 4 && !restingFrames);
                    Check(tag + "with animations on the sweep starts at the left end and runs on frames", moving.Count == 1 && moving[0].Start <= 2 && movingFrames);
                    store.Preferences.Waveform = "wave"; capsule.Set(Phase.Idle); capsule.Set(Phase.Recording); Drain();
                }
                var size = (capsule.ActualWidth, capsule.ActualHeight); var look = (shell.Background, shell.BorderBrush, shell.CornerRadius);
                foreach (var phase in new[] { Phase.Recording, Phase.Continuous, Phase.Processing, Phase.Inserting }) {
                    capsule.Set(phase);
                    for (int i = 0; i < 40; i++) capsule.Wave.Advance(.35 + .3 * Math.Sin(i / 3.0), store.Preferences.Waveform, 1 / 60.0);
                    capsule.UpdateLayout(); Drain();
                    Check(tag + phase + " keeps the same size and look and stays visible", (capsule.ActualWidth, capsule.ActualHeight) == size && (shell.Background, shell.BorderBrush, shell.CornerRadius) == look && capsule.IsVisible && !capsule.IsActive);
                    if (shots != null) Shoot(capsule, Path.Combine(shots, $"capsule-{theme}-{palette}{(palette == "custom" ? "-" + accent : "")}-{phase.ToString().ToLowerInvariant()}.png"), theme == "light");
                }
                capsule.Set(Phase.Idle); Drain();
                Check(tag + "idle hides the capsule", !capsule.IsVisible);
            } finally { capsule.Close(); if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }

    /// PFLOW_CAPSULE_SHOTS=<folder>: the capsule as it shows on screen, recording Wave, recording Lines and processing, in
    /// the Pesh and Aurora palettes and a custom one, in the light theme over white and the dark theme over a dark grey,
    /// at 100% and 200%. Files: capsule-{theme}-{palette}-{scale}-{state}.png, to put beside the Mac's capsule.
    static void CapsuleRenders()
    {
        string? folder = Environment.GetEnvironmentVariable("PFLOW_CAPSULE_SHOTS");
        if (folder == null) return;
        Directory.CreateDirectory(folder);
        foreach (string theme in new[] { "light", "dark" }) foreach (string palette in new[] { "pesh", "aurora", "custom" }) {
            string root = Path.Combine(Path.GetTempPath(), "pflow-capsule-shots-fictional-" + Guid.NewGuid().ToString("N"));
            var store = new StateStore(root); store.Preferences.Theme = theme; store.Preferences.Palette = palette;
            if (palette == "custom") { store.Preferences.CustomAccent = store.Preferences.Accent = "3366FF"; store.Preferences.WaveBlend = "FFBB66"; }
            else store.Preferences.Accent = palette == "aurora" ? "4EE5B3" : "FF9DC4";
            var capsule = new Capsule(store);
            try {
                foreach (var (state, style, phase) in new[] { ("recording-wave", "wave", Phase.Recording), ("recording-lines", "lines", Phase.Recording), ("processing", "wave", Phase.Processing) }) {
                    // A fresh take per state (the scale follows the take's own peak); the capsule's frame clock reads the saved style.
                    store.Preferences.Waveform = style; capsule.Set(Phase.Idle); capsule.Set(phase);
                    // Speech-like: syllables rise and fall a few times a second (each level is held 40 ms by WaveMotion).
                    for (int i = 0; i < 90; i++) capsule.Wave.Advance(phase == Phase.Recording ? .8 * (.15 + .85 * Math.Pow(Math.Abs(Math.Sin(i / 2.1)), 2)) : 0, style, 1 / 30.0);
                    capsule.UpdateLayout(); Drain();
                    foreach (double scale in new[] { 1.0, 2.0 }) {
                        var content = (FrameworkElement)capsule.Content; const int margin = 12;
                        int width = (int)Math.Ceiling(content.ActualWidth) + 2 * margin, height = (int)Math.Ceiling(content.ActualHeight) + 2 * margin;
                        var scene = new DrawingVisual();
                        using (var dc = scene.RenderOpen()) {
                            dc.DrawRectangle(new SolidColorBrush(theme == "light" ? Colors.White : Color.FromRgb(32, 32, 32)), null, new Rect(0, 0, width, height));
                            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(-margin, -margin, width, height),
                                ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, width, height) }, null, new Rect(0, 0, width, height));
                        }
                        var shot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Round(width * scale), (int)Math.Round(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); shot.Render(scene);
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
                        using var file = File.Create(Path.Combine(folder, $"capsule-{theme}-{palette}-{scale * 100:F0}-{state}.png")); encoder.Save(file);
                    }
                }
                Console.WriteLine($"capsule renders ({theme}, {palette}): {capsule.ActualWidth} x {capsule.ActualHeight} DIP");
            } finally { capsule.Close(); if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }

    /// The Settings Appearance picker (W1): Wave and Lines, 100 x 20 each, drawn by the capsule's routine with the Mac's
    /// shadow. PFLOW_SHOTS=<folder> writes appearance-420-{theme}.png (the page at 420 px) and appearance-picker-{theme}.png
    /// (the two cards at 3x), light and dark.
    static void NativeAppearancePicker()
    {
        string? shots = Environment.GetEnvironmentVariable("PFLOW_SHOTS");
        foreach (string theme in new[] { "light", "dark" }) {
            string root = Path.Combine(Path.GetTempPath(), "pflow-appearance-fictional-" + Guid.NewGuid().ToString("N"));
            var store = new StateStore(root); store.Preferences.Theme = theme; store.SavePreferences();
            using var hook = new KeyboardHook(_ => { }) { Enabled = false };
            var window = new SettingsWindow(store, new Whisper(root), new LocalTextModel(root), hook, () => { }, () => false) { ShowActivated = false, Width = 420, Height = 740 };
            try {
                window.Show(); window.UpdateLayout(); Drain();
                var pickers = Descendants<WaveformPreview>(window).ToList();
                Check($"{theme}: the Appearance picker shows Wave and Lines at 100 x 20 with the Mac's shadow",
                    pickers.Count == 2 && pickers.All(p => p.ActualWidth == 100 && p.ActualHeight == 20 && p.Effect is DropShadowEffect { Opacity: .25 }));
                if (shots != null && pickers.Count == 2) {
                    pickers[0].BringIntoView(); window.UpdateLayout(); Drain();
                    Shoot(window, Path.Combine(shots, $"appearance-420-{theme}.png"), theme == "light");
                    var cards = (FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(pickers[0]));
                    while (cards is not System.Windows.Controls.Primitives.UniformGrid && VisualTreeHelper.GetParent(cards) is FrameworkElement up) cards = up;
                    var shot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(cards.ActualWidth * 3), (int)Math.Ceiling(cards.ActualHeight * 3), 96 * 3, 96 * 3, PixelFormats.Pbgra32);
                    var scene = new DrawingVisual();
                    using (var dc = scene.RenderOpen()) {
                        dc.DrawRectangle((Brush)window.FindResource("PeshBackground"), null, new Rect(0, 0, cards.ActualWidth, cards.ActualHeight));
                        dc.DrawRectangle(new VisualBrush(cards) { Stretch = Stretch.None }, null, new Rect(0, 0, cards.ActualWidth, cards.ActualHeight));
                    }
                    shot.Render(scene);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
                    using var file = File.Create(Path.Combine(shots, $"appearance-picker-{theme}.png")); encoder.Save(file);
                }
            } finally { window.Close(); Drain(); if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
