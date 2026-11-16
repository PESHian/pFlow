namespace PFlow.Core;

/// The words a field that cannot take a word back gets while a take is spoken (a browser field typed
/// with keys, LiveKeyField). This text only ever grows, by whole words at its end, and never changes a
/// word it gave out: the finished text replaces all of them when the take ends.
///
/// Whisper revises its newest words on every update, and now and then an older one. 0.1.29 typed what
/// two updates agreed on, letter for letter from the start, and stopped for the take at the first
/// revision (every one of twelve fictional recordings stopped, after 13 words on average). 0.1.30 typed
/// only what the merger had kept, which is a whole Whisper segment and a second more: safe, but a
/// sentence late (5 s median and 8 to 10 s worst in the fictional mail page; 14 s in the owner's Gmail take).
///
/// The rule, with `Hold` = 1 and `Run` = 2:
///  1. Two updates in a row are lined up word by word (longest common subsequence of the words' keys:
///     no case, no punctuation, LiveTextUnits).
///  2. The place this text has reached is carried from the older update to the newer one. A word the
///     recognizer added, dropped, split or respelled before that place moves the place with it and
///     changes nothing already given out.
///  3. Everything before the end of the last run of `Run` words both updates share, less the newest
///     `Hold` words, is given out the way the newer update spells it. Older words that still differ
///     between the two updates go out too: waiting for them holds the whole sentence back, and the
///     finished text fixes them.
///  4. An update that has lost the newest words already given out (a window that heard no speech) is
///     passed over; the next one is lined up with the last update that had them.
///  5. An update with the very same words as the one before brought nothing new, so nothing is held back.
///  6. Every word the merger has kept is given out at once, as in 0.1.30: this text is never behind that rule.
public sealed class LiveSettledWords
{
    public const int Hold = 1, Run = 2;
    /// The most words lined up after the part both updates begin with; a longer difference settles nothing.
    public const int MostCompared = 400;

    readonly int hold, run;
    string[] previous = [];
    int reached;
    /// What the field gets. Grows only at its end.
    public string Text { get; private set; } = "";
    /// How many words of the newest transcript this text covers. A word the recognizer added before this place
    /// after the fact was never given out, so `Text` can hold fewer words than this.
    public int Reached => reached;
    /// Updates passed over by rule 4, for the diagnostic report.
    public int PassedOver { get; private set; }

    public LiveSettledWords(int hold = Hold, int run = Run) { this.hold = Math.Max(0, hold); this.run = Math.Max(1, run); }

    /// The newest whole transcript of the take, and the part of it the merger has kept (its beginning). Returns `Text`.
    public string Next(string transcript, string kept = "")
    {
        var scalars = transcript.EnumerateRunes().ToArray();
        var words = LiveTextUnits.Units(transcript).Where(unit => unit.Key.Length > 0).ToList();
        var keys = words.Select(word => word.Key).ToArray();

        int prefix = 0;
        while (prefix < previous.Length && prefix < keys.Length && previous[prefix] == keys[prefix]) prefix++;
        int n = Math.Min(previous.Length - prefix, MostCompared), m = Math.Min(keys.Length - prefix, MostCompared);
        // pairs[i] = the newer word lined up with older word prefix + i, or -1.
        var pairs = Align(previous, keys, prefix, n, m);

        // Rule 2: carry the place.
        int place;
        if (reached <= prefix) place = reached;
        else {
            int last = reached - prefix - 1;
            if (last >= n) place = Math.Min(keys.Length, reached); // beyond what was compared: by position
            else if (pairs[last] >= 0) place = prefix + pairs[last] + 1;
            else {
                int before = last, after = last;
                while (before >= 0 && pairs[before] < 0) before--;
                while (after < n && pairs[after] < 0) after++;
                int olderFrom = before + 1, newerFrom = before >= 0 ? pairs[before] + 1 : 0;
                int olderGap = after - olderFrom, newerGap = (after < n ? pairs[after] : keys.Length - prefix) - newerFrom;
                int done = last + 1 - olderFrom;
                // Rule 4: the newest words given out are gone from the end of the transcript.
                if (after >= n && newerGap < done) { PassedOver++; return Text; }
                // The same share of the newer words, rounded up: a word is passed over rather than given twice.
                place = prefix + newerFrom + (int)(((long)done * newerGap + olderGap - 1) / olderGap);
            }
        }

        // Rule 3: the end of the last shared run of `run` words.
        int stable = prefix >= run ? prefix : 0;
        for (int i = 0; i < n;) {
            if (pairs[i] < 0) { i++; continue; }
            int length = 1;
            while (i + length < n && pairs[i + length] == pairs[i] + length) length++;
            if (length >= run) stable = prefix + pairs[i] + length;
            i += length;
        }
        // Rule 5: the very same words again.
        bool same = previous.Length > 0 && prefix == previous.Length && prefix == keys.Length;
        int target = Math.Min(stable, keys.Length) - (same ? 0 : hold);
        // Rule 6: every word the merger has kept (they begin the transcript).
        target = Math.Max(target, Math.Min(keys.Length, LiveTextUnits.Units(kept).Count(unit => unit.Key.Length > 0)));
        if (target > place) {
            Text = LiveTextUnits.Join(Text, LiveTextUnits.Slice(scalars, words[place].Start, words[target - 1].End));
            place = target;
        }
        reached = place; previous = keys;
        return Text;
    }

    /// Longest common subsequence of older[from, from + n) and newer[from, from + m), matching at the first chance.
    static int[] Align(string[] older, string[] newer, int from, int n, int m)
    {
        var pairs = new int[n];
        Array.Fill(pairs, -1);
        if (n == 0 || m == 0) return pairs;
        var length = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                length[i, j] = older[from + i] == newer[from + j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
        for (int i = 0, j = 0; i < n && j < m;) {
            if (older[from + i] == newer[from + j]) { pairs[i] = j; i++; j++; }
            else if (length[i + 1, j] >= length[i, j + 1]) i++;
            else j++;
        }
        return pairs;
    }
}
