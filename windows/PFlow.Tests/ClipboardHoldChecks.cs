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
    sealed class Board { public string Text = ""; public uint Sequence = 41; public bool Busy; public void Set(string text) { Text = text; Sequence++; } }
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
        SecondTakeEndsEarly(); SecondTakeSucceeds(); MootReturn(); ReadyCopies(); LazyOfferChecks();
        Console.WriteLine($"{passed} clipboard return checks passed.");
        return passed;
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

    static void LazyOfferChecks()
    {
        const long TargetPid = 4200, OtherPid = 9999;

        // 1. Target app reads at 0.2 s -> hastens put-back at 0.4 s (TargetAppRead), no 5 s card.
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); board.Set(PersonText);
            int shown = 0, closed = 0; PutBackRule logged = PutBackRule.None;
            Lease hold;
            using (hold = new Lease(returns, board)) {
                hold.Put(FirstWords);
                hold.BeginLazy(TargetPid);
                hold.OnShowNotTakenCard = () => shown++;
                hold.OnCloseNotTakenCard = () => closed++;
                hold.OnPutBack = r => logged = r;
                hold.MarkKeySent(0);
            }
            hold.RecordRead(200, TargetPid);
            returns.Tick(350, board.Sequence);
            Check("lazy target read at 0.2 s: waits full 200 ms grace before put-back", board.Text == FirstWords && returns.Count == 1);
            returns.Tick(400, board.Sequence);
            Check("lazy target read at 0.2 s: put back at 0.4 s with TargetAppRead rule and no 5 s card",
                board.Text == PersonText && returns.Count == 0 && logged == PutBackRule.TargetAppRead && shown == 0 && closed == 0);
        }

        // 2. Read at 6 s (after 5 s card is up): card shows once at 5 s, closes on read at 6 s, puts back at 6.2 s.
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); board.Set(PersonText);
            int shown = 0, closed = 0; PutBackRule logged = PutBackRule.None;
            Lease hold;
            using (hold = new Lease(returns, board)) {
                hold.Put(FirstWords);
                hold.BeginLazy(TargetPid);
                hold.OnShowNotTakenCard = () => shown++;
                hold.OnCloseNotTakenCard = () => closed++;
                hold.OnPutBack = r => logged = r;
                hold.MarkKeySent(0);
                hold.MarkStepAReady();
            }
            returns.Tick(4800, board.Sequence);
            Check("lazy slow read: no card before 5 s", shown == 0 && board.Text == FirstWords);
            returns.Tick(5000, board.Sequence);
            returns.Tick(5400, board.Sequence);
            Check("lazy slow read: 5 s card shows once and words stay on clipboard", shown == 1 && closed == 0 && board.Text == FirstWords);
            hold.RecordRead(6000, TargetPid);
            returns.Tick(6000, board.Sequence);
            Check("lazy slow read: read at 6 s closes card and waits 200 ms grace", closed == 1 && board.Text == FirstWords);
            returns.Tick(6200, board.Sequence);
            Check("lazy slow read: put back at 6.2 s with TargetAppRead rule", board.Text == PersonText && returns.Count == 0 && logged == PutBackRule.TargetAppRead);
        }

        // 3. Never read: 5 s card shows once, words stay until 30 s, then card closes and clipboard goes back.
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); board.Set(PersonText);
            int shown = 0, closed = 0; PutBackRule logged = PutBackRule.None;
            using (var hold = new Lease(returns, board)) {
                hold.Put(FirstWords);
                hold.BeginLazy(TargetPid);
                hold.OnShowNotTakenCard = () => shown++;
                hold.OnCloseNotTakenCard = () => closed++;
                hold.OnPutBack = r => logged = r;
                hold.MarkKeySent(0);
                hold.MarkStepAReady();
            }
            for (long t = 0; t < LazyClipboardState.MaxHoldMs; t += 200) returns.Tick(t, board.Sequence);
            Check("lazy never read: card shown once and words stay until 30 s", shown == 1 && closed == 0 && board.Text == FirstWords && returns.Count == 1);
            returns.Tick(LazyClipboardState.MaxHoldMs, board.Sequence);
            Check("lazy never read: at 30 s card closes and clipboard goes back with Timeout30s",
                closed == 1 && board.Text == PersonText && returns.Count == 0 && logged == PutBackRule.Timeout30s);
        }

        // 4. Read BEFORE the key (VM agent / clipboard tool): moves take to Step A timer, never hastens, no 5 s card.
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); board.Set(PersonText);
            int shown = 0; PutBackRule logged = PutBackRule.None;
            Lease hold;
            using (hold = new Lease(returns, board)) {
                hold.Put(FirstWords);
                hold.BeginLazy(TargetPid);
                hold.OnShowNotTakenCard = () => shown++;
                hold.OnPutBack = r => logged = r;
                hold.RecordRead(10, OtherPid); // Before MarkKeySent!
                hold.MarkKeySent(50);
            }
            returns.Tick(6000, board.Sequence);
            Check("lazy read before key: waits for Step A timer and never shows 5 s card", board.Text == FirstWords && shown == 0 && returns.Count == 1);
            hold.MarkStepAReady();
            returns.Tick(6200, board.Sequence);
            Check("lazy read before key: restores once Step A timer passes with ReadBeforeKeyTimer",
                board.Text == PersonText && returns.Count == 0 && logged == PutBackRule.ReadBeforeKeyTimer);
        }

        // 5. Read by another app or unnamed reader (Chrome OpenClipboard(NULL)) just after the key:
        //    never hastens before Step A timer; puts back once Step A timer passes (OtherReadAfterTimer).
        foreach (long? reader in new long?[] { OtherPid, null }) {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); board.Set(PersonText);
            int shown = 0; PutBackRule logged = PutBackRule.None;
            Lease hold;
            using (hold = new Lease(returns, board)) {
                hold.Put(FirstWords);
                hold.BeginLazy(TargetPid);
                hold.OnShowNotTakenCard = () => shown++;
                hold.OnPutBack = r => logged = r;
                hold.MarkKeySent(0);
            }
            hold.RecordRead(50, reader);
            returns.Tick(400, board.Sequence);
            Check($"lazy reader={(reader?.ToString() ?? "unnamed")}: does not hasten before Step A timer", board.Text == FirstWords && returns.Count == 1);
            hold.MarkStepAReady();
            returns.Tick(600, board.Sequence);
            Check($"lazy reader={(reader?.ToString() ?? "unnamed")}: restores after Step A timer with OtherReadAfterTimer",
                board.Text == PersonText && returns.Count == 0 && logged == PutBackRule.OtherReadAfterTimer && shown == 0);
        }

        // 6. Second take while first waits AND while its 5 s card is up: adopts original copy and closes 5 s card.
        foreach (long secondAt in new long[] { 1000, 6000 }) {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); board.Set(PersonText);
            int shown = 0, closed = 0; Saved? original;
            using (var first = new Lease(returns, board)) {
                original = first.Held;
                first.Put(FirstWords);
                first.BeginLazy(TargetPid);
                first.OnShowNotTakenCard = () => shown++;
                first.OnCloseNotTakenCard = () => closed++;
                first.MarkKeySent(0);
                first.MarkStepAReady();
            }
            for (long t = 0; t <= secondAt; t += 200) returns.Tick(t, board.Sequence);
            using (var second = new Lease(returns, board)) {
                Check($"lazy second take at {secondAt} ms adopts original copy and closes card if up",
                    second.Held == original && returns.Count == 0 && (secondAt < 5000 ? closed == 0 : shown == 1 && closed == 1));
                second.Put(SecondWords);
                Check($"lazy second take at {secondAt} ms restores original copy after its own paste",
                    second.RestoreWithRule(PutBackRule.TargetAppRead) && board.Text == PersonText);
            }
            Check($"lazy second take at {secondAt} ms frees original copy once back", original!.Freed && returns.Count == 0);
        }

        // 7. His newer copy wins while 5 s card is up: closes card, logs NewerCopyMoot, never overwrites newer copy.
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); board.Set(PersonText);
            int shown = 0, closed = 0; PutBackRule logged = PutBackRule.None;
            using (var hold = new Lease(returns, board)) {
                hold.Put(FirstWords);
                hold.BeginLazy(TargetPid);
                hold.OnShowNotTakenCard = () => shown++;
                hold.OnCloseNotTakenCard = () => closed++;
                hold.OnPutBack = r => logged = r;
                hold.MarkKeySent(0);
                hold.MarkStepAReady();
            }
            returns.Tick(5200, board.Sequence);
            board.Set(Newer);
            returns.Tick(5400, board.Sequence);
            Check("lazy newer copy wins: closes 5 s card, logs NewerCopyMoot, never overwrites newer copy",
                shown == 1 && closed == 1 && logged == PutBackRule.NewerCopyMoot && board.Text == Newer && returns.Count == 0);
        }

        // 8. Cached second read does not reset target read timestamp or break grace timing.
        {
            var returns = new ClipboardHold<Saved>.Returns(); var board = new Board(); board.Set(PersonText);
            Lease hold;
            using (hold = new Lease(returns, board)) {
                hold.Put(FirstWords);
                hold.BeginLazy(TargetPid);
                hold.MarkKeySent(0);
            }
            hold.RecordRead(100, TargetPid);
            hold.RecordRead(250, TargetPid); // cached second read
            returns.Tick(300, board.Sequence); // 200 ms after FIRST read (100), only 50 ms after second (250)
            Check("lazy cached second read does not delay put-back past 200 ms from first target read",
                board.Text == PersonText && returns.Count == 0);
        }

        // 9. NotTaken card text: exact plan line, no paste-again instruction.
        {
            var lines = InsertionPrompt.CardLines(Delivery.NotTakenStatus, DeliveryCard.NotTaken);
            Check("NotTaken card has exact reason and no paste-again hint",
                lines.Reason == "The app hasn't taken the text. It's still on your clipboard." && lines.Hint == "");
        }
    }
}
