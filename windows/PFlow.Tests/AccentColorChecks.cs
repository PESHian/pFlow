using PFlow.Core;

// W11: the Copy card's Copy button was hard to read hovered or pressed (the shared Button style put the theme's hover
// colour behind the accent's ink: black on 2B203A, 1.37:1). Accent-filled buttons keep an accent fill that moves away
// from the ink. Over every palette accent, the default and a grid of custom accents: each state's text reads at least
// 4.5:1 and no worse than at rest, and hover and pressed are visibly different from rest (a luminance step, or the edge).
internal static class AccentColorChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }

    public static void Run()
    {
        int Hex(string value) => AccentColors.Parse(value);
        // Every palette accent (pesh, aurora, solar), every colour of the palettes' gradients, the named custom accents
        // (101010, 777777, FFFFFF), both sides of the ink threshold (757575 white ink, 767676 black ink), and a 6x6x6 grid.
        var named = new[] { "FF9DC4", "4EE5B3", "FFBB66", "E04F8C", "7C4DFF", "52F0DD", "9DFF5C", "3DFF85", "65BFFF", "FF7188", "101010", "777777", "FFFFFF", "757575", "767676", "000000" };
        var accents = named.Select(Hex).ToList();
        for (int r = 0; r < 256; r += 51) for (int g = 0; g < 256; g += 51) for (int b = 0; b < 256; b += 51) accents.Add(r << 16 | g << 8 | b);

        Check("ink: black above luminance 0.179, white at or below (757575 white, 767676 black, FF9DC4 black, 101010 white)",
            AccentColors.Ink(Hex("757575")) == AccentColors.White && AccentColors.Ink(Hex("767676")) == AccentColors.Black
            && AccentColors.Ink(Hex("FF9DC4")) == AccentColors.Black && AccentColors.Ink(Hex("101010")) == AccentColors.White);
        Check("ink: reads at least 4.5:1 at rest on every accent", accents.All(a => AccentColors.Contrast(AccentColors.Ink(a), a) >= 4.5));

        string? worst = null;
        foreach (int accent in accents) {
            int ink = AccentColors.Ink(accent); double rest = AccentColors.Contrast(ink, accent);
            foreach (var (name, state, step) in new[] { ("hover", AccentColors.Hover(accent), AccentColors.HoverStep), ("pressed", AccentColors.Pressed(accent), AccentColors.PressedStep) }) {
                double text = AccentColors.Contrast(ink, state.Fill), moved = AccentColors.Contrast(accent, state.Fill);
                bool away = ink == AccentColors.Black ? AccentColors.Luminance(state.Fill) >= AccentColors.Luminance(accent) : AccentColors.Luminance(state.Fill) <= AccentColors.Luminance(accent);
                bool visible = moved >= step || state.Edge;
                bool edgeOnlyWhenNeeded = !state.Edge || (AccentColors.Contrast(accent, ink == AccentColors.Black ? AccentColors.White : AccentColors.Black) < step && state.Fill == (ink == AccentColors.Black ? AccentColors.White : AccentColors.Black));
                if (worst == null && !(text >= 4.5 && text >= rest - 1e-9 && away && visible && edgeOnlyWhenNeeded))
                    worst = $"{AccentColors.Hex(accent)} {name}: fill {AccentColors.Hex(state.Fill)} text {text:F2} rest {rest:F2} step {moved:F2} edge {state.Edge}";
            }
        }
        Check("every accent, hovered and pressed: the fill moves away from the ink, the text reads at least 4.5:1 and no worse than at rest, the state is visibly different (luminance step or edge), and the edge only where the step cannot be reached"
            + (worst == null ? "" : " — first failure " + worst), worst == null);

        var pink = Hex("FF9DC4"); var hover = AccentColors.Hover(pink); var pressed = AccentColors.Pressed(pink);
        Check("default FF9DC4 (black ink): hover and pressed are lighter pinks, no edge, contrast with the rest fill at least 1.2 and 1.4, pressed further than hover",
            !hover.Edge && !pressed.Edge && AccentColors.Contrast(pink, hover.Fill) >= 1.2 && AccentColors.Contrast(pink, pressed.Fill) >= 1.4
            && AccentColors.Luminance(pressed.Fill) > AccentColors.Luminance(hover.Fill) && AccentColors.Luminance(hover.Fill) > AccentColors.Luminance(pink)
            && AccentColors.Contrast(AccentColors.Black, hover.Fill) > AccentColors.Contrast(AccentColors.Black, pink));
        Check("the old hover (the theme's hover colour behind black ink) was the bug: 2B203A under black reads 1.37:1", Math.Round(AccentColors.Contrast(AccentColors.Black, Hex("2B203A")), 2) == 1.37);
        var dark = Hex("5E35B1");
        Check("a dark custom accent 5E35B1 (white ink): hover and pressed are darker, the text reads better than at rest", AccentColors.Ink(dark) == AccentColors.White
            && AccentColors.Luminance(AccentColors.Hover(dark).Fill) < AccentColors.Luminance(dark) && AccentColors.Contrast(AccentColors.White, AccentColors.Pressed(dark).Fill) > AccentColors.Contrast(AccentColors.White, dark));
        Check("FFFFFF (black ink) cannot get lighter: white with the ink edge, hovered and pressed", AccentColors.Hover(AccentColors.White) == new AccentColors.State(AccentColors.White, true)
            && AccentColors.Pressed(AccentColors.White) == new AccentColors.State(AccentColors.White, true));
        Check("101010 (white ink) is nearly black: black with the ink edge", AccentColors.Hover(Hex("101010")) == new AccentColors.State(AccentColors.Black, true));
        Check("777777 (black ink, just above the threshold): lighter, no edge", AccentColors.Ink(Hex("777777")) == AccentColors.Black && !AccentColors.Hover(Hex("777777")).Edge
            && AccentColors.Luminance(AccentColors.Hover(Hex("777777")).Fill) > AccentColors.Luminance(Hex("777777")));
        Check("hex: parsed and written as six digits", AccentColors.Parse("ff9dc4") == 0xFF9DC4 && AccentColors.Hex(0x0A0B0C) == "0A0B0C" && AccentColors.Blend(0x000000, 0xFFFFFF, .5) == 0x808080);
        Console.WriteLine($"{passed} accent colour checks passed.");
    }
}
