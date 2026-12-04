using PFlow.Core;

// W029 fix round 2, from the re-review of fix round 1. Finding 1: a take that took the person's copy over from a
// waiting return (a paste into an app that did not answer) and then ended before its words went on (a refused check,
// Escape, a busy clipboard) let `using` free the copy: pFlow's first words stayed on the clipboard and the person's
// copy was gone. Now the copy goes back to that return, which waits on as before. Finding 2: a return a newer copy
// made moot held Quit, the uninstaller and updates for up to 30 s. ClipboardHold is the app's rule; Lease below does
// ClipboardLease's clipboard work on a pretend clipboard, in the same order and with the same refusals.
internal static class ClipboardHoldChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }
    const string PersonText = "Fictional person's own copy", FirstWords = "Fictional first take.", SecondWords = "Fictional second take.", Newer = "Fictional newer copy";

    /// The clipboard: its text, its sequence number (one more for every change, as Windows counts), and another
    /// program holding it (Busy).
    sealed class Board { public string Text = ""; public uint Sequence = 41; public bool Busy; public bool TargetOwner = true; public long Now = 100; public bool Answers; public int Asked; public void Set(string text) { Text = text; Sequence++; } }
    /// A saved copy of the clipboard; Freed once pFlow let it go.
    sealed class Saved(string text) { public readonly string Text = text; public bool Freed; }
    /// The app the words were pasted into: whether it answers now, and how often pFlow asked.
    sealed class App { public bool Answers; public int Asked; public bool Ask() { Asked++; return Answers; } }

    sealed class Lease : ClipboardHold<Saved>
    {
        readonly Board board;
        public Lease(Returns returns, Board board, bool preserve = true, bool readyOnly = false) : base(returns, preserve, board.Sequence)
        {
            this.board = board;
            if (Copy != null || readyOnly) return;
            if (preserve && board.Busy) throw new InvalidOperationException("The clipboard is busy. Your text is in History.");
            Copy = new Saved(preserve ? board.Text : ""); SourceSequence = board.Sequence;
        }
        public Saved? Held => Copy;
        public bool Finish(long now, bool sent, bool answers) => FinishExternalCopy(now, sent, () => answers,
            () => !board.Busy && InspectExternalCopy(board.Sequence, board.TargetOwner));
        protected override bool ResolveExternalCopy() => FinishExternalCopy(board.Now, true, () => { board.Asked++; return board.Answers; },
            () => !board.Busy && InspectExternalCopy(board.Sequence, board.TargetOwner));
        public bool Ready(Saved saved, uint source) => Adopt(saved, source, board.Sequence);
        public void Put(string words)
        {
            if (board.Busy) throw new InvalidOperationException("The clipboard is busy. Your text is in History.");
            if (Preserve && board.Sequence != SourceSequence) throw new InvalidOperationException("The clipboard changed. Your text is in History.");
            Installed = true; board.Set(words); InstalledSequence = board.Sequence;
        }
        protected override bool? PutBack(Saved copy, uint ours, out uint clipboard)
        {
            clipboard = ours;
            if (board.Busy) return false;
            if (board.Sequence != ours) return null;
            board.Set(copy.Text); clipboard = board.Sequence;
            return true;
        }
        protected override void Free(Saved copy) => copy.Freed = true;
    }

    public static int Run()
    {
        passed = 0;
        IgnoredCopies(); ExternalCopies(); SecondTakeEndsEarly(); SecondTakeSucceeds(); MootReturn(); ReadyCopies();
        Console.WriteLine($"{passed} clipboard return checks passed.");
        return passed;
    }

    static void ExternalCopies()
    {
        foreach (bool busy in new[] { false, true }) {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board { Text = PersonText };
            var lease = new Lease(returns, board);
            uint before = board.Sequence;
            lease.BeginExternalCopy();
            Check("unchanged sequence rejected", !lease.ObserveExternalCopy(before, before, true));
            board.Set("Docs slice");
            uint unlocked = board.Sequence; // Poll sees EmptyClipboard, before Chrome finishes its formats.
            board.Sequence += 3;
            Check("unlocked sequence precedes locked formats", unlocked == before + 1 && board.Sequence == before + 4);
            Check("wrong starting sequence rejected", !lease.ObserveExternalCopy(before - 1, board.Sequence, true));
            Check("foreign process rejected under lock", !lease.ObserveExternalCopy(before, board.Sequence, false));
            Check("multi-format copy adopted under lock", lease.ObserveExternalCopy(before, board.Sequence, true));
            board.Busy = busy;
            Check("rejected external copy restore or pending", lease.Restore() == !busy);
            lease.Dispose(); board.Busy = false; returns.Tick(100, board.Sequence);
            Check("rejected busy/cancel copy returns person", board.Text == PersonText && returns.Count == 0);
        }
        var waiting = new ClipboardHold<Saved>.Returns(); var delayed = new Board { Text = PersonText };
        var pending = new Lease(waiting, delayed);
        pending.BeginExternalCopy();
        Check("unresponsive wait retains copy", !pending.Finish(1000, true, false));
        pending.Dispose(); delayed.Now = 1100;
        waiting.Tick(delayed.Now, delayed.Sequence);
        Check("timeout retains saved copy", waiting.Count == 1 && pending.Held != null);
        Check("pending responsiveness asks throttled", delayed.Asked == 0);
        delayed.Set("Late Docs slice"); delayed.Sequence += 3; delayed.Now = 1600;
        waiting.Tick(delayed.Now, delayed.Sequence);
        Check("late copy restored without manual observation", delayed.Text == PersonText && waiting.Count == 0);

    }

    static void IgnoredCopies()
    {
        foreach (bool sent in new[] { false, true }) {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board { Text = PersonText };
            var lease = new Lease(returns, board); lease.BeginExternalCopy();
            Check("ignored/view-only or unsent copy finishes immediately", lease.Finish(1000, sent, sent) && lease.Restore());
            lease.Dispose(); board.Set(Newer); returns.Tick(1200, board.Sequence);
            Check("same-browser manual copy survives ignored copy", board.Text == Newer && returns.Count == 0);
        }
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board { Text = PersonText };
            var lease = new Lease(returns, board); lease.BeginExternalCopy();
            Check("hung browser waits", !lease.Finish(1000, true, false));
            board.Set(Newer); board.TargetOwner = false;
            Check("another process copy never adopted", lease.Finish(1100, true, false) && lease.Restore() && board.Text == Newer);
            lease.Dispose();
        }
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board { Text = PersonText };
            var lease = new Lease(returns, board); lease.BeginExternalCopy();
            Check("unresponsive copy waits initially", !lease.Finish(1000, true, false));
            Check("responsive empty copy ends wait", lease.Finish(1600, true, true) && lease.Restore());
            lease.Dispose(); Check("empty copy leaves no pending lease", returns.Count == 0);
        }
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board { Text = PersonText };
            var lease = new Lease(returns, board); lease.BeginExternalCopy(); board.Busy = true;
            Check("locked clipboard waits", !lease.Finish(1000, true, true));
            Check("hung/locked cap is absolute", lease.Finish(ClipboardReturn.LimitMs, true, false));
            lease.Dispose(); Check("cap releases pending lease", returns.Count == 0);
        }
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board { Text = PersonText };
            var lease = new Lease(returns, board); uint before = board.Sequence; lease.BeginExternalCopy();
            board.Set("Docs slice"); board.Busy = true;
            Check("observed locked copy waits", !lease.Finish(1000, true, true));
            board.Busy = false;
            Check("observed locked copy restored", lease.Finish(1100, true, true) && lease.Restore() && board.Text == PersonText);
            lease.Dispose();
        }
    }

    static void ReadyCopies()
    {
        var freshReturns = new ClipboardHold<Saved>.Returns(); var freshBoard = new Board(); freshBoard.Set(PersonText);
        var fresh = new Saved(PersonText);
        using (var lease = new Lease(freshReturns, freshBoard, readyOnly: true)) {
            Check("ready copy adopted without another read", lease.Ready(fresh, freshBoard.Sequence));
            lease.Put(SecondWords); Check("ready copy goes on and comes back", lease.Restore() && freshBoard.Text == PersonText);
        }
        Check("ready copy freed after return", fresh.Freed);
        var stale = new Saved(PersonText);
        using (var lease = new Lease(freshReturns, freshBoard, readyOnly: true)) Check("ready old number not used", !lease.Ready(stale, freshBoard.Sequence - 1) && stale.Freed && lease.Held == null);
        var unused = new Saved(PersonText);
        using (var lease = new Lease(freshReturns, freshBoard, readyOnly: true)) lease.Ready(unused, freshBoard.Sequence);
        Check("unused ready copy freed", unused.Freed);
        var (returns, board, person, _) = FirstTake();
        var ready = new Saved("Fictional unused copy");
        using (var next = new Lease(returns, board)) {
            Check("waiting return copy wins over ready copy", next.Ready(ready, board.Sequence) && next.Held == person && ready.Freed);
        }
    }

    /// The first take at 0 ms: the person's copy saved, pFlow's words on, the app did not answer (ClipboardReturn:
    /// the words stay until it answers again), so the return waits.
    static (ClipboardHold<Saved>.Returns Returns, Board Board, Saved Person, App App) FirstTake()
    {
        var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); var app = new App();
        board.Set(PersonText);
        Saved person;
        using (var first = new Lease(returns, board)) {
            person = first.Held!;
            first.Put(FirstWords);
            if (ClipboardReturn.After(keepCopy: false, appMayStillRead: true) != ClipboardReturn.Plan.WhenAppAnswers) throw new Exception("FAIL: fixture: a busy app's paste waits");
            first.Defer(app.Ask, 0);
        }
        if (returns.Count != 1 || board.Text != FirstWords) throw new Exception("FAIL: fixture: the first take's return waits with pFlow's words on the clipboard");
        return (returns, board, person, app);
    }
    /// The 200 ms timer (ClipboardLease.RestorePending) from `from` until the person's copy is back; when, or -1.
    static long TickUntilBack(ClipboardHold<Saved>.Returns returns, Board board, long from, long until)
    {
        for (long now = from; now <= until; now += 200) { returns.Tick(now, board.Sequence); if (board.Text == PersonText) return now; }
        return -1;
    }

    /// A second take within the 30 s takes the copy over, then ends before its words go on: four ways.
    static void SecondTakeEndsEarly()
    {
        var exits = new (string Name, Action<ClipboardHold<Saved>.Returns, Board> Take)[] {
            ("a check before Put refuses (the focus changed)", (returns, board) => {
                using var second = new Lease(returns, board);
                if (second.Held == null || returns.Count != 0) throw new Exception("FAIL: fixture: the second take took the copy over");
                throw new InvalidOperationException("The focus changed. Your text is in History.");
            }),
            ("Escape cancels before Put", (returns, board) => {
                using var escape = new CancellationTokenSource(); escape.Cancel();
                using var second = new Lease(returns, board);
                escape.Token.ThrowIfCancellationRequested();
                second.Put(SecondWords);
            }),
            ("another program holds the clipboard, so Put gives up", (returns, board) => {
                board.Busy = true;
                try { using var second = new Lease(returns, board); second.Put(SecondWords); } finally { board.Busy = false; }
            }),
        };
        foreach (var (name, take) in exits) {
            var (returns, board, person, app) = FirstTake();
            string? ended = null;
            try { take(returns, board); } catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { ended = error.GetType().Name + ": " + error.Message; }
            Check($"fix round 2, {name} ({ended}): the person's copy waits again with the first take's return, never freed, pFlow's first words still on",
                ended != null && returns.Count == 1 && !person.Freed && board.Text == FirstWords && returns.Any(board.Sequence));
            Check($"fix round 2, {name}: while the app does not answer, the first words stay (its paste may still run)", TickUntilBack(returns, board, 2000, 10_000) < 0 && returns.Count == 1 && !person.Freed);
            app.Answers = true;
            long back = TickUntilBack(returns, board, 10_200, 20_000);
            Check($"fix round 2, {name}: the person's copy is back once the app has answered for a second ({back - 10_200} ms after it answered), and the wait is over",
                back - 10_200 >= ClipboardReturn.SettleMs && back - 10_200 <= ClipboardReturn.SettleMs + 2 * ClipboardReturn.AskEveryMs + 200 && returns.Count == 0 && person.Freed && !returns.Any(board.Sequence));
        }
        {
            var (returns, board, person, app) = FirstTake();
            try { using var second = new Lease(returns, board); throw new InvalidOperationException("The focus changed. Your text is in History."); } catch (InvalidOperationException) { }
            long back = TickUntilBack(returns, board, 5000, 40_000);
            Check($"fix round 2: an app that never answers: the copy is back at the first take's 30 s, not later ({back} ms)", back >= ClipboardReturn.LimitMs && back <= ClipboardReturn.LimitMs + 200 && returns.Count == 0);
        }
        {
            var (returns, board, person, app) = FirstTake();
            string? ended = null;
            try { using var second = new Lease(returns, board); board.Set(Newer); second.Put(SecondWords); } catch (InvalidOperationException error) { ended = error.Message; }
            Check($"fix round 2, a newer copy during the second take ({ended}): the person's copy never goes over it, and nothing waits",
                ended != null && !returns.Any(board.Sequence) && board.Text == Newer && person.Freed && TickUntilBack(returns, board, 2000, 40_000) < 0 && board.Text == Newer);
        }
    }

    /// The second take's words go on: it carries the person's copy, which comes back after its own paste.
    static void SecondTakeSucceeds()
    {
        {
            var (returns, board, person, app) = FirstTake();
            using (var second = new Lease(returns, board)) {
                Check("fix round 1 kept: a take during the wait takes the person's copy over and never saves pFlow's words in its place", second.Held == person && returns.Count == 0);
                second.Put(SecondWords);
                Check("success: the second take's paste answered (ClipboardReturn.Plan.Now): the person's copy is back at once",
                    ClipboardReturn.After(false, false) == ClipboardReturn.Plan.Now && second.Restore() && board.Text == PersonText);
            }
            Check("success: nothing waits, the first take's return is not brought back, the copy is let go only after it is back",
                returns.Count == 0 && !returns.Any(board.Sequence) && person.Freed);
            uint after = board.Sequence;
            for (long now = 2000; now <= 40_000; now += 200) returns.Tick(now, board.Sequence);
            Check("success: through the first take's 30 s nothing touches the clipboard again", board.Sequence == after && board.Text == PersonText && app.Asked == 0);
        }
        {
            var (returns, board, person, app) = FirstTake();
            var next = new App();
            using (var second = new Lease(returns, board)) { second.Put(SecondWords); second.Defer(next.Ask, 2000); }
            Check("success, its own app busy too: the second take's return waits with the person's copy", returns.Count == 1 && !person.Freed && board.Text == SecondWords);
            next.Answers = true;
            long back = TickUntilBack(returns, board, 2000, 40_000);
            Check($"success, its own app busy too: the copy is back once that app has answered for a second ({back} ms)", back >= 2000 + ClipboardReturn.SettleMs && back <= 2000 + ClipboardReturn.SettleMs + 2 * ClipboardReturn.AskEveryMs + 200 && returns.Count == 0 && person.Freed);
        }
    }

    /// Finding 2: Quit, the uninstaller and updates (ClipboardLease.Waiting) stop waiting for a return once it is moot.
    static void MootReturn()
    {
        {
            var (returns, board, person, app) = FirstTake();
            Check("finding 2: a return still to make holds Quit and updates", returns.Any(board.Sequence) && returns.Count == 1);
            board.Set(Newer);
            Check("finding 2: a newer copy ends the wait at once (Quit and updates go ahead), not at 30 s; the newer copy stays",
                !returns.Any(board.Sequence) && returns.Count == 0 && board.Text == Newer && person.Freed);
        }
        {
            var (returns, board, person, app) = FirstTake();
            board.Set(Newer);
            returns.Tick(400, board.Sequence);
            Check($"finding 2: the 200 ms timer ends a moot return before its moment, without asking the app ({app.Asked} asks)", returns.Count == 0 && app.Asked == 0 && board.Text == Newer && person.Freed);
        }
        {
            var (returns, board, person, app) = FirstTake();
            bool held = true;
            for (long now = 0; now < ClipboardReturn.LimitMs; now += 200) { returns.Tick(now, board.Sequence); held &= returns.Any(board.Sequence) && board.Text == FirstWords; }
            Check("finding 2: no newer copy and the app silent: Quit and updates still wait the whole 30 s, the words still on", held && !person.Freed);
            returns.Tick(ClipboardReturn.LimitMs, board.Sequence);
            Check("finding 2: at 30 s the person's copy is back and nothing waits", board.Text == PersonText && !returns.Any(board.Sequence) && person.Freed);
        }
    }
}
