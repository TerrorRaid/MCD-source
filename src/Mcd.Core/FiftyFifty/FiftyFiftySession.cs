using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mcd.Core.Localization;

namespace Mcd.Core.FiftyFifty;

/// <summary>Steps of the 50/50 guide (NeedCoffee4That, "DIY Library: 50/50").</summary>
public enum FiftyStep
{
    Step1,          // Test your game without mods
    Step2,          // Add the first half
    Step3,          // Dig a little deeper (double-check the other half of "Untested")
    Step4,          // Getting closer
    Step5,          // Digging even deeper (double-check the other half of "Tested - Faulty")
    Finale,         // Step Six: The Grand Finale
    Combo,          // Extra (not in the guide): mods that only break together
    ComboCheck,
    Done,
    BaselineFailed, // The error happens without any mods
}

public sealed class ComboState
{
    public List<string> Base { get; set; } = new();   // always in for these tests
    public List<string> Req { get; set; } = new();    // culprits found so far
    public List<string> Cand { get; set; } = new();   // still being searched
    public List<string> All { get; set; } = new();
    public List<string>? Found { get; set; }          // set while opening a folder from a found combination
    public string? FolderId { get; set; }
    public int Lo { get; set; }
    public int Hi { get; set; }
    public int Mid { get; set; }
}

public sealed record TestRecord(int Round, FiftyStep Step, int Units, int Files, bool Error, DateTime When);

/// <summary>Everything that must survive closing the app: written to disk after every change.</summary>
public sealed class SessionState
{
    public int Version { get; set; } = 1;
    public string ModsFolder { get; set; } = "";
    public string WorkFolder { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime TestStarted { get; set; }
    public FiftyStep Step { get; set; }
    public int Round { get; set; }
    public bool FlaggedFirst { get; set; }
    public bool FlaggedRoundDone { get; set; }
    public Dictionary<string, TestUnit> Units { get; set; } = new();
    public List<string> Untested { get; set; } = new();
    public List<string> Faulty { get; set; } = new();
    public List<string> Clear { get; set; } = new();
    public List<string> Broken { get; set; } = new();
    public List<string> Testing { get; set; } = new();
    public List<string> Parked { get; set; } = new();
    public List<List<string>> Combos { get; set; } = new();
    public int BrokenAtLastFinale { get; set; }
    /// <summary>The final test still failed with nothing left to test (e.g. only MCCC / Better Exceptions in).</summary>
    public bool EndedWithError { get; set; }
    public ComboState? Combo { get; set; }
    public List<TestRecord> History { get; set; } = new();
    /// <summary>Error files that existed when the current test started (path -> last write ticks).</summary>
    public Dictionary<string, long> ErrorFilesBefore { get; set; } = new();
}

public sealed class GameRunningException : InvalidOperationException
{
    public GameRunningException() : base(Loc.T("ff.err.game_running")) { }
}

public sealed class StartOptions
{
    public required string ModsFolder { get; init; }
    public required IReadOnlyList<TestUnit> Units { get; init; }
    public bool FlaggedFirst { get; init; }
    /// <summary>Where the three guide folders go; default "Documents\MCD 50-50".</summary>
    public string? WorkFolder { get; init; }
}

/// <summary>
/// The 50/50 method as described in the guide, with MCD doing the moving:
/// three folders outside the Sims folders ("Untested", "Tested - Faulty",
/// "Tested - Clear"), localthumbcache deleted before every test, never separating
/// files of the same mod, and a final test with all cleared mods back in place.
/// </summary>
public sealed class FiftyFiftySession
{
    public const string UntestedName = "Untested";
    public const string FaultyName = "Tested - Faulty";
    public const string ClearName = "Tested - Clear";
    public const string KeptAsideName = "Kept aside (MCCC, Better Exceptions)";

    private static readonly string[] GameProcesses = { "TS4_x64", "TS4_DX9_x64", "TS4" };
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Stack<string> _undo = new();
    public SessionState S { get; private set; }

    private FiftyFiftySession(SessionState s) { S = s; }

    public static string StateFile => Path.Combine(AppPaths.DataDir, "fiftyfifty", "session.json");

    // ------------------------------------------------------------------ queries

    public FiftyStep Step => S.Step;
    public int Round => S.Round;
    public bool IsFinished => S.Step is FiftyStep.Done or FiftyStep.BaselineFailed;
    public IEnumerable<TestUnit> Units(IEnumerable<string> ids) => ids.Where(S.Units.ContainsKey).Select(id => S.Units[id]);
    public IReadOnlyList<TestUnit> Testing => Units(S.Testing).ToList();
    public IReadOnlyList<TestUnit> Broken => Units(S.Broken).ToList();
    public IReadOnlyList<IReadOnlyList<TestUnit>> Combos => S.Combos.Select(c => (IReadOnlyList<TestUnit>)Units(c).ToList()).ToList();
    public IReadOnlyList<TestUnit> Helpers => S.Units.Values.Where(u => u.IsHelper).ToList();
    public string UserFolder => Directory.GetParent(S.ModsFolder)!.FullName;
    public bool CanUndo => _undo.Count > 0;

    public int CountFiles(IEnumerable<string> ids) => Units(ids).Sum(u => u.FileCount);
    public int UntestedCount => CountUnits(S.Untested) + CountUnits(S.Parked) + (S.Step == FiftyStep.Step1 ? CountUnits(S.Testing) : 0);
    public int FaultyCount => CountUnits(S.Faulty);
    public int ClearCount => CountUnits(S.Clear) + (S.Combo is { } c ? c.All.Count(id => !S.Testing.Contains(id) && !S.Broken.Contains(id)) : 0);
    private int CountUnits(IEnumerable<string> ids) => ids.Count(S.Units.ContainsKey);

    /// <summary>Upper estimate of tests left for a single broken mod (about two per halving).</summary>
    public int EstimatedRoundsLeft
    {
        get
        {
            int pool = S.Untested.Count + S.Faulty.Count + S.Parked.Count + S.Testing.Count;
            return pool <= 1 ? 1 : 2 * (int)Math.Ceiling(Math.Log2(pool)) + 1;
        }
    }

    public static bool IsGameRunning()
    {
        foreach (var name in GameProcesses)
        {
            var procs = Process.GetProcessesByName(name);
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (any) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ lifecycle

    public static FiftyFiftySession? LoadExisting()
    {
        try
        {
            if (!File.Exists(StateFile)) return null;
            var s = JsonSerializer.Deserialize<SessionState>(File.ReadAllText(StateFile), Json);
            return s is null ? null : new FiftyFiftySession(s);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Step One: every mod out (MCCC and Better Exceptions too), for a clean baseline.</summary>
    public static FiftyFiftySession Start(StartOptions o)
    {
        if (IsGameRunning()) throw new GameRunningException();
        var mods = Path.TrimEndingDirectorySeparator(Path.GetFullPath(o.ModsFolder));
        var work = o.WorkFolder ?? DefaultWorkFolder(mods);
        var s = new SessionState
        {
            ModsFolder = mods,
            WorkFolder = work,
            Started = DateTime.Now,
            Step = FiftyStep.Step1,
            Round = 1,
            FlaggedFirst = o.FlaggedFirst,
        };
        foreach (var u in o.Units)
        {
            u.Location = Bucket.Mods;
            s.Units[u.Id] = u;
        }
        // Flagged mods first (optional): they lead the list, so the first half is built from them.
        var order = o.Units.Where(u => !u.IsHelper)
            .OrderByDescending(u => o.FlaggedFirst && u.Flagged)
            .Select(u => u.Id);
        s.Untested.AddRange(order);

        var session = new FiftyFiftySession(s);
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "README - MCD 50-50.txt"), Loc.T("ff.readme", ("mods", mods)));
        session.Sync();
        session.PrepareTest();
        return session;
    }

    /// <summary>"Documents\MCD 50-50": outside the Sims folders, on the same drive as Mods.</summary>
    public static string DefaultWorkFolder(string modsFolder)
    {
        var user = Directory.GetParent(Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsFolder)));              // ...\The Sims 4
        var docs = user?.Parent?.Parent ?? user?.Parent ?? user;  // ...\Documents
        return Path.Combine(docs?.FullName ?? modsFolder, "MCD 50-50");
    }

    /// <summary>Records the answer for the current test and sets up the next one.</summary>
    public void Answer(bool errorHappened)
    {
        if (IsGameRunning()) throw new GameRunningException();
        _undo.Push(JsonSerializer.Serialize(S, Json));
        var testing = S.Testing.ToList();
        S.History.Add(new TestRecord(S.Round, S.Step, testing.Count, CountFiles(testing), errorHappened, DateTime.Now));
        Transition(errorHappened, testing);
        if (!IsFinished || S.Step == FiftyStep.Done)
            Advance();
        Sync();
        if (!IsFinished) PrepareTest();
        else Save();
    }

    /// <summary>Takes back the last answer (files are moved back accordingly).</summary>
    public void Undo()
    {
        if (_undo.Count == 0) return;
        if (IsGameRunning()) throw new GameRunningException();
        var locations = S.Units.Values.ToDictionary(u => u.Id, u => u.Location);
        S = JsonSerializer.Deserialize<SessionState>(_undo.Pop(), Json)!;
        // Files are where the newer state put them; let Sync move them back.
        foreach (var u in S.Units.Values)
            if (locations.TryGetValue(u.Id, out var loc)) u.Location = loc;
        RelocateSplitUnits(locations);
        Sync();
        PrepareTest();
    }

    /// <summary>Puts every file back in the Mods folder and ends the 50/50.</summary>
    public void StopAndRestore()
    {
        if (IsGameRunning()) throw new GameRunningException();
        foreach (var u in S.Units.Values) u.Location = MoveUnit(u, u.Location, Bucket.Mods);
        Cleanup(keepFaulty: false);
    }

    /// <summary>Ends a finished 50/50; broken mods stay in "Tested - Faulty" unless asked otherwise.</summary>
    public void Finish(bool keepBrokenOut)
    {
        if (IsGameRunning()) throw new GameRunningException();
        var brokenIds = S.Broken.Concat(S.Combos.SelectMany(c => c)).ToHashSet();
        foreach (var u in S.Units.Values)
        {
            var target = keepBrokenOut && brokenIds.Contains(u.Id) ? Bucket.Faulty : Bucket.Mods;
            u.Location = MoveUnit(u, u.Location, target);
        }
        if (keepBrokenOut && brokenIds.Count > 0)
            File.WriteAllText(Path.Combine(BucketPath(Bucket.Faulty), "MCD 50-50 result.txt"), ResultText());
        Cleanup(keepFaulty: keepBrokenOut && brokenIds.Count > 0);
    }

    public string ResultText()
    {
        var lines = new List<string> { Loc.T("ff.result.header", ("date", DateTime.Now.ToString("g", Loc.Culture))), "" };
        foreach (var u in Broken)
        {
            lines.Add("* " + u.Name);
            lines.AddRange(u.Files.Select(f => "    " + f));
        }
        foreach (var c in Combos)
        {
            lines.Add("* " + Loc.T("ff.result.combo"));
            foreach (var u in c) lines.AddRange(u.Files.Select(f => "    " + f));
        }
        return string.Join(Environment.NewLine, lines);
    }

    // ------------------------------------------------------------------ the guide

    private void Transition(bool error, List<string> t)
    {
        switch (S.Step)
        {
            case FiftyStep.Step1:
                S.Step = error ? FiftyStep.BaselineFailed : FiftyStep.Step2;
                break;

            case FiftyStep.Step2:
                if (error)
                {
                    if (t.Count == 1) ConfirmSingle(t[0], S.Faulty);
                    else S.Faulty.AddRange(t);
                    S.Step = FiftyStep.Step3;
                }
                else S.Clear.AddRange(t);                       // repeat Step Two
                break;

            case FiftyStep.Step3:
                if (error)
                {
                    if (t.Count == 1) ConfirmSingle(t[0], S.Untested);
                    else S.Untested.AddRange(t);                // back into "Untested", repeat Step Two
                    S.Step = FiftyStep.Step2;
                }
                else { S.Clear.AddRange(t); S.Step = FiftyStep.Step4; }
                break;

            case FiftyStep.Step4:
                if (error)
                {
                    S.Parked.Clear();
                    if (t.Count == 1) ConfirmSingle(t[0], S.Faulty);
                    else S.Parked.AddRange(t);                  // waits in "Untested" during Step Five
                    S.Step = FiftyStep.Step5;
                }
                else S.Clear.AddRange(t);                       // repeat Step Four
                break;

            case FiftyStep.Step5:
                S.Untested.AddRange(S.Parked);
                S.Parked.Clear();
                if (error)
                {
                    if (t.Count == 1) ConfirmSingle(t[0], S.Faulty);
                    else S.Faulty.AddRange(t);
                    S.Step = FiftyStep.Step4;
                }
                else { S.Clear.AddRange(t); S.Step = FiftyStep.Step2; }
                break;

            case FiftyStep.Finale:
                if (!error) { S.Clear = t; S.Step = FiftyStep.Done; break; }
                if (t.Count == 0) { S.EndedWithError = true; S.Step = FiftyStep.Done; break; }
                if (S.Broken.Count == S.BrokenAtLastFinale)
                {
                    // Every half tested clear on its own, yet everything together fails:
                    // some mods only break in combination (an extra step, not in the guide).
                    S.Combo = new ComboState { Cand = t.ToList(), All = t.ToList(), Lo = 1, Hi = t.Count };
                    S.Step = FiftyStep.Combo;
                }
                else
                {
                    S.BrokenAtLastFinale = S.Broken.Count;
                    S.Untested = t.ToList();                    // "Go back to Step Two"
                    S.Step = FiftyStep.Step2;
                }
                break;

            case FiftyStep.Combo:
            {
                var c = S.Combo!;
                if (error) c.Hi = c.Mid; else c.Lo = c.Mid + 1;
                if (c.Lo >= c.Hi || c.Lo > c.Cand.Count)
                {
                    // Clamp: answers that contradict earlier ones must not run past the list.
                    int k = Math.Clamp(c.Lo, 1, c.Cand.Count);
                    c.Req.Add(c.Cand[k - 1]);
                    c.Cand = c.Cand.Take(k - 1).ToList();
                    S.Step = FiftyStep.ComboCheck;
                }
                break;
            }

            case FiftyStep.ComboCheck:
            {
                var c = S.Combo!;
                if (error || c.Cand.Count == 0)
                {
                    var found = c.Found is null
                        ? c.Base.Concat(c.Req).ToList()
                        : c.Found.Where(id => id != c.FolderId).Concat(c.Req).ToList();
                    var folder = found.FirstOrDefault(id => S.Units[id].Splittable);
                    if (folder is not null)
                    {
                        // Open the folder: which of its files, together with the others, cause it?
                        var kids = SplitUnit(folder);
                        S.Combo = new ComboState
                        {
                            Base = found.Where(id => id != folder).ToList(),
                            Cand = kids, All = c.All.Where(id => id != folder).Concat(kids).ToList(),
                            Found = found, FolderId = folder, Lo = 1, Hi = kids.Count,
                        };
                        S.Step = FiftyStep.Combo;
                    }
                    else
                    {
                        S.Combos.Add(found);
                        S.Clear = c.All.Where(id => !found.Contains(id)).ToList();
                        S.Combo = null;
                        S.Step = FiftyStep.Done;
                    }
                }
                else { c.Lo = 1; c.Hi = c.Cand.Count; S.Step = FiftyStep.Combo; }
                break;
            }
        }
    }

    /// <summary>One unit errored on its own: it is broken, or (a category folder) gets opened up.</summary>
    private void ConfirmSingle(string id, List<string> suspects)
    {
        if (S.Units[id].Splittable) suspects.AddRange(SplitUnit(id));
        else S.Broken.Add(id);
    }

    private List<string> SplitUnit(string id)
    {
        var parent = S.Units[id];
        var kids = UnitBuilder.Split(parent);
        S.Units.Remove(id);
        foreach (var k in kids)
        {
            k.Location = parent.Location;
            k.Flagged = parent.Flagged && k.Flagged;
            S.Units[k.Id] = k;
        }
        return kids.Select(k => k.Id).ToList();
    }

    /// <summary>Chooses the next test set, skipping steps that have nothing to test.</summary>
    private void Advance()
    {
        for (int guard = 0; guard < 64; guard++)
        {
            switch (S.Step)
            {
                case FiftyStep.Step2:
                    if (S.Untested.Count == 0) { S.Step = FiftyStep.Step4; continue; }
                    S.Testing = FirstHalf(S.Untested);
                    Take(S.Untested, S.Testing);
                    break;
                case FiftyStep.Step3:
                    S.Testing = S.Untested.ToList(); S.Untested.Clear();
                    if (S.Testing.Count == 0) { S.Step = FiftyStep.Step4; continue; }
                    break;
                case FiftyStep.Step4:
                    if (S.Faulty.Count == 0) { S.Step = S.Untested.Count > 0 ? FiftyStep.Step2 : FiftyStep.Finale; continue; }
                    S.Testing = FirstHalf(S.Faulty);
                    Take(S.Faulty, S.Testing);
                    break;
                case FiftyStep.Step5:
                    S.Testing = S.Faulty.ToList(); S.Faulty.Clear();
                    if (S.Testing.Count == 0) { S.Untested.AddRange(S.Parked); S.Parked.Clear(); S.Step = FiftyStep.Step2; continue; }
                    break;
                case FiftyStep.Finale:
                    S.Testing = S.Clear.ToList(); S.Clear.Clear();
                    break;
                case FiftyStep.Combo:
                {
                    var c = S.Combo!;
                    if (c.Cand.Count == 1)
                    {
                        // Only one candidate: it is the culprit (the full set is known to fail).
                        c.Req.Add(c.Cand[0]);
                        c.Cand.Clear();
                        S.Step = FiftyStep.ComboCheck;
                        continue;
                    }
                    c.Mid = (c.Lo + c.Hi) / 2;
                    S.Testing = c.Base.Concat(c.Req).Concat(c.Cand.Take(c.Mid)).ToList();
                    break;
                }
                case FiftyStep.ComboCheck:
                    // Nothing left to search: the culprits are already known to fail together.
                    if (S.Combo!.Cand.Count == 0) { Transition(true, new List<string>()); continue; }
                    S.Testing = S.Combo.Base.Concat(S.Combo.Req).ToList();
                    break;
                case FiftyStep.Done:
                    S.Testing.Clear();
                    break;
            }
            S.Round++;
            return;
        }
    }

    /// <summary>The guide's "select half": balanced by file count, never empty, never everything.</summary>
    private List<string> FirstHalf(List<string> pool)
    {
        // Optional: the very first Step Two tests exactly the mods the scan flagged.
        if (S.FlaggedFirst && !S.FlaggedRoundDone && S.Step == FiftyStep.Step2)
        {
            S.FlaggedRoundDone = true;
            var flagged = pool.Where(id => S.Units[id].Flagged).ToList();
            if (flagged.Count > 0 && flagged.Count < pool.Count) return flagged;
        }
        if (pool.Count <= 1) return pool.ToList();
        int total = pool.Sum(id => S.Units[id].FileCount);
        int acc = 0;
        var half = new List<string>();
        foreach (var id in pool)
        {
            int n = S.Units[id].FileCount;
            if (half.Count > 0 && acc + n > total / 2.0) break;
            half.Add(id);
            acc += n;
        }
        if (half.Count == pool.Count) half.RemoveAt(half.Count - 1);
        return half;
    }

    private static void Take(List<string> from, List<string> items)
    {
        var set = items.ToHashSet();
        from.RemoveAll(set.Contains);
    }

    // ------------------------------------------------------------------ files

    private Bucket Desired(TestUnit u)
    {
        if (u.IsHelper)
            return S.Step is FiftyStep.Step1 or FiftyStep.BaselineFailed ? Bucket.KeptAside : Bucket.Mods;
        if (S.Step == FiftyStep.Done)
            return S.Broken.Contains(u.Id) || S.Combos.Any(c => c.Contains(u.Id)) ? Bucket.Faulty : Bucket.Mods;
        if (S.Testing.Contains(u.Id) && S.Step != FiftyStep.Step1) return Bucket.Mods;
        if (S.Faulty.Contains(u.Id) || S.Broken.Contains(u.Id)) return Bucket.Faulty;
        if (S.Clear.Contains(u.Id)) return Bucket.Clear;
        if (S.Combo is { } c && c.All.Contains(u.Id)) return Bucket.Clear;
        return Bucket.Untested;
    }

    /// <summary>Moves every unit's files to where the current step needs them, then saves.</summary>
    public void Sync()
    {
        foreach (var u in S.Units.Values)
        {
            var want = Desired(u);
            if (u.Location != want) u.Location = MoveUnit(u, u.Location, want);
        }
        Save();
    }

    public string BucketPath(Bucket b) => b switch
    {
        Bucket.Mods => S.ModsFolder,
        Bucket.Untested => Path.Combine(S.WorkFolder, UntestedName),
        Bucket.Faulty => Path.Combine(S.WorkFolder, FaultyName),
        Bucket.Clear => Path.Combine(S.WorkFolder, ClearName),
        _ => Path.Combine(S.WorkFolder, KeptAsideName),
    };

    private Bucket MoveUnit(TestUnit u, Bucket from, Bucket to)
    {
        if (from == to) return to;
        var src = BucketPath(from);
        var dst = BucketPath(to);
        foreach (var rel in u.Files)
        {
            var a = Path.Combine(src, rel);
            var b = Path.Combine(dst, rel);
            if (!File.Exists(a))
            {
                if (File.Exists(b)) continue;      // already moved (e.g. an interrupted earlier attempt)
                FindAndMove(rel, b);               // moved by hand? look in the other buckets
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(b)!);
            if (File.Exists(b))
                throw new IOException(Loc.T("ff.err.both_places", ("file", rel)));
            File.Move(a, b);
            RemoveEmptyDirs(Path.GetDirectoryName(a)!, src);
        }
        Save();
        return to;
    }

    private void FindAndMove(string rel, string target)
    {
        foreach (var b in Enum.GetValues<Bucket>())
        {
            var p = Path.Combine(BucketPath(b), rel);
            if (!File.Exists(p) || string.Equals(p, target, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(p, target);
            RemoveEmptyDirs(Path.GetDirectoryName(p)!, BucketPath(b));
            return;
        }
        // Missing everywhere: the user deleted it. Nothing to move.
    }

    /// <summary>After an undo, units that had been split may not exist in the restored state.</summary>
    private void RelocateSplitUnits(Dictionary<string, Bucket> newer)
    {
        foreach (var u in S.Units.Values.Where(u => !newer.ContainsKey(u.Id)))
        {
            // Its files may be spread over several buckets; FindAndMove will gather them.
            u.Location = Bucket.Mods == Desired(u) ? Bucket.Untested : Bucket.Mods;
        }
    }

    private static void RemoveEmptyDirs(string dir, string root)
    {
        try
        {
            var r = Path.GetFullPath(root).TrimEnd('\\', '/');
            var d = Path.GetFullPath(dir).TrimEnd('\\', '/');
            while (d.Length > r.Length && d.StartsWith(r, StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any())
            {
                Directory.Delete(d);
                d = Path.GetDirectoryName(d)!;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Cleanup(bool keepFaulty)
    {
        foreach (var b in new[] { Bucket.Untested, Bucket.Clear, Bucket.KeptAside, Bucket.Faulty })
        {
            if (b == Bucket.Faulty && keepFaulty) continue;
            var p = BucketPath(b);
            if (Directory.Exists(p) && !Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Any())
                try { Directory.Delete(p, recursive: true); } catch (IOException) { }
        }
        var readme = Path.Combine(S.WorkFolder, "README - MCD 50-50.txt");
        if (!keepFaulty && File.Exists(readme)) File.Delete(readme);
        if (Directory.Exists(S.WorkFolder) && !Directory.EnumerateFileSystemEntries(S.WorkFolder).Any())
            Directory.Delete(S.WorkFolder);
        if (File.Exists(StateFile)) File.Delete(StateFile);
        _undo.Clear();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
        var tmp = StateFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(S, Json));
        File.Move(tmp, StateFile, overwrite: true);
    }

    // ------------------------------------------------------------------ before each test

    /// <summary>Deletes localthumbcache.package (as the guide says, every time) and notes existing error files.</summary>
    public bool PrepareTest()
    {
        bool deleted = false;
        var cache = Path.Combine(UserFolder, "localthumbcache.package");
        try
        {
            if (File.Exists(cache)) { File.Delete(cache); deleted = true; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        S.TestStarted = DateTime.Now;
        S.ErrorFilesBefore = ErrorFiles().ToDictionary(f => f.FullName, f => f.LastWriteTimeUtc.Ticks, StringComparer.OrdinalIgnoreCase);
        Save();
        return deleted;
    }

    /// <summary>Error files written since the current test started (game, MCCC, Better Exceptions).</summary>
    public IReadOnlyList<FileInfo> NewErrorFiles() =>
        ErrorFiles().Where(f => !S.ErrorFilesBefore.TryGetValue(f.FullName, out var t) || f.LastWriteTimeUtc.Ticks > t)
            .OrderByDescending(f => f.LastWriteTimeUtc).ToList();

    private IEnumerable<FileInfo> ErrorFiles()
    {
        foreach (var dir in new[] { UserFolder, S.ModsFolder })
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.TopDirectoryOnly).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                var n = f.Name.ToLowerInvariant();
                if (n.Contains("exception") && (f.Extension.ToLowerInvariant() is ".txt" or ".html" or ".log" or ".htm"))
                    yield return f;
            }
        }
    }
}
