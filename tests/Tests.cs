// Tests.exe unit | e2e | audit | tools | setup | clean
// Only ever modifies the made-up program "ZzUproot Dummy". audit and tools are read-only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;
using Uproot;

static class Tests
{
    static int fail, pass;
    static void Ok(bool c, string n) { if (c) pass++; else { fail++; Console.WriteLine("FAIL " + n); } }
    static void Eq(object a, object b, string n) { Ok(Equals(a, b), n + ": got [" + a + "] want [" + b + "]"); }

    const string Un = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ZzUprootDummy", Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static string Inst = Path.Combine(Local, @"Programs\ZzUproot Dummy"), Data = Path.Combine(Roam, "ZzUproot Dummy"), PubData = Path.Combine(Local, @"ZzTestCorp\ZzUproot Dummy"), Vague = Path.Combine(Local, @"ZzTestCorp\Dummy"), Near = Path.Combine(Local, "ZzUproot Dummy Tools");
    static string Lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), @"Programs\ZzUproot Dummy.lnk");

    static void Setup(string mode)
    {
        foreach (string d in new[] { Inst, Data, PubData, Near, Vague }) { Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "file.txt"), "dummy"); }
        string exe = Path.Combine(Inst, "DummyUninstall.exe");
        File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DummyUninstall.exe"), exe, true);
        using (var k = Registry.CurrentUser.CreateSubKey(Un)) { k.SetValue("DisplayName", "ZzUproot Dummy 1.2.3"); k.SetValue("Publisher", "ZzTestCorp Inc."); k.SetValue("DisplayVersion", "1.2.3"); k.SetValue("InstallLocation", Inst); k.SetValue("UninstallString", exe + (mode == "cancel" ? " cancel" : "")); }
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\ZzUproot Dummy")) k.SetValue("a", "b");
        using (var k = Registry.CurrentUser.CreateSubKey(Run)) k.SetValue("ZzUproot \"Dummy\"", "\"" + exe + "\" /tray");
        dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic s = sh.CreateShortcut(Lnk); s.TargetPath = exe; s.Save();
    }
    static void Clean()
    {
        foreach (string d in new[] { Inst, Data, Path.Combine(Local, "ZzTestCorp"), Near }) if (Directory.Exists(d)) Directory.Delete(d, true);
        if (File.Exists(Lnk)) File.Delete(Lnk);
        Registry.CurrentUser.DeleteSubKeyTree(Un, false); Registry.CurrentUser.DeleteSubKeyTree(@"Software\ZzUproot Dummy", false);
        using (var k = Registry.CurrentUser.OpenSubKey(Run, true)) if (k != null) k.DeleteValue("ZzUproot \"Dummy\"", false);
    }

    static void Unit()
    {
        string home = Paths.Profile, pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (string bad in new[] { "", "C:\\", "D:\\", @"C:\Windows", @"C:\Windows\System32\foo", @"C:\Users", home, home + @"\Documents", home + @"\Desktop", home + @"\Downloads", home + @"\AppData", Local, Roam, Local + @"\Microsoft", Local + @"\Packages", Local + @"\Programs", Local + @"\Temp", pf, pf + @"\WindowsApps\x", pf + @"\Common Files", pf + @"\Common Files\Microsoft Shared\x", @"\\server\share\x", @"C:\pagefile.sys", @"C:\Program Files\Foo\..\..\Windows", "relative\\x", @"C:\ProgramData", @"C:\ProgramData\Microsoft", @"C:/Windows/", home + @"\.ssh" })
            Ok(!Guard.SafePath(bad), "SafePath must refuse " + bad);
        foreach (string good in new[] { pf + @"\Foo", Local + @"\Programs\Foo", @"C:\Games\Foo", Roam + @"\Foo", pf + @"\Google\Chrome" }) Ok(Guard.SafePath(good), "SafePath should allow " + good);
        foreach (string bad in new[] { "Software", @"Software\Microsoft", @"Software\Classes", @"Software\Classes\.txt", @"Software\WOW6432Node", @"Software\WOW6432Node\Microsoft", @"Software\Google", @"Software\Microsoft\Windows", @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\Microsoft\Windows\CurrentVersion\Uninstall\", @"Software\Microsoft\Windows\CurrentVersion\Run", @"SYSTEM\x\y", "" })
            Ok(!Guard.SafeKey("HKLM", bad), "SafeKey must refuse " + bad);
        Ok(Guard.SafeKey("HKLM", Un), "SafeKey uninstall entry"); Ok(Guard.SafeKey("HKCU", @"Software\Foo"), "SafeKey Foo"); Ok(Guard.SafeKey("HKCU", @"Software\Google\Chrome"), "SafeKey vendor child");
        Ok(!Guard.Inside(@"C:\Foobar", @"C:\Foo"), "Inside is by folder, not prefix"); Ok(Guard.Inside(@"C:\foo\x", @"C:\Foo"), "Inside ignores case");
        Eq(Names.Product("Foo Player 3.2.1 (64-bit)"), "fooplayer", "Product"); Eq(Names.Product("VirtualDJ 2026"), "virtualdj", "Product year"); Eq(Names.Product("7-Zip 24.08 (x64)"), "7zip", "7zip");
        Eq(Names.ShortProduct("Mozilla Firefox (x64 en-US)", "Mozilla"), "firefox", "Short");
        Eq(Cmd.Parse("\"C:\\A b\\u.exe\" /S").ToString(), "(C:\\A b\\u.exe, /S)", "quoted"); Eq(Cmd.Parse("MsiExec.exe /I{X}").ToString(), "(MsiExec.exe, /I{X})", "msi"); Eq(Cmd.Parse(@"C:\No Such Dir\my app\u.exe /S --x").ToString(), @"(C:\No Such Dir\my app\u.exe, /S --x)", "unquoted");
        var msi = new InstalledApp { UninstallString = "MsiExec.exe /I{12345678-1234-1234-1234-123456789012}", KeyPath = "x\\y" };
        Eq(Uninstaller.Command(msi, true).Item2, "/X{12345678-1234-1234-1234-123456789012} /passive /norestart", "msi repair turned into uninstall");
        string h = "Name          Id            Version Available Source\r\n" + new string('-', 55) + "\r\n", t = "\r   - \r" + h + "Foo Player    Foo.Player    1.0     2.0       winget\r\nLong Na…      Bar.Long…     1.1     1.2       winget\r\n2 upgrades available.\r\n";
        var u = Updates.Parse(t); Eq(u.Count, 2, "winget rows"); if (u.Count > 0) Eq(u[0].Id + u[0].Current + u[0].Latest, "Foo.Player1.02.0", "winget cols");
        Ok(Updates.Install(new Update { Id = "a & calc" }).StartsWith("Its ID"), "winget id is validated"); Ok(StoreApps.Remove(new StoreApp { FullName = "x'; calc" }) == "Unexpected package name", "package name is validated");
    }

    // Works only on folders it creates beside itself.
    static void Guards()
    {
        string t = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "guard-test"); if (Directory.Exists(t)) Directory.Delete(t, true);
        string proj = t + "\\proj", nm = proj + "\\node_modules", bare = t + "\\bare\\node_modules", other = t + "\\keep";
        foreach (string d in new[] { nm + "\\a\\b", bare, other }) { Directory.CreateDirectory(d); File.WriteAllText(d + "\\f.txt", "x"); }
        File.WriteAllText(proj + "\\package.json", "{}");
        Func<Uproot.Clean, string, string, string> run = (c, title, p) => Storage.Run(new StorageItem { Action = c, Title = title, Path = p, Folders = new List<string> { p } });
        Eq(run(Uproot.Clean.Cache, "npm cache", other), "Not a known cache", "cache delete refuses other paths"); Ok(Directory.Exists(other), "other folder kept");
        Eq(run(Uproot.Clean.Dependencies, "x", other), "Not a project package folder", "refuses non node_modules"); Eq(run(Uproot.Clean.Dependencies, "x", bare), "Not a project package folder", "refuses node_modules without package.json"); Ok(Directory.Exists(bare), "bare kept");
        Eq(run(Uproot.Clean.Tip, "x", other), "Nothing to clear", "tips are never deleted"); Eq(run(Uproot.Clean.UserFile, "x", @"C:\pagefile.sys"), "Protected location", "protected file refused");
        Eq(run(Uproot.Clean.OllamaModel, "x", "a\" & calc"), "Unexpected model name", "model name validated"); Eq(Catalog.Install(new Suggestion { Id = "--x & calc" }), "Unexpected package ID", "package id validated");
        Eq(run(Uproot.Clean.Dependencies, "x", nm), "", "deletes project packages"); Ok(!Directory.Exists(nm) && File.Exists(proj + "\\package.json"), "only node_modules went");
        Eq(Storage.OllamaName(@"registry.ollama.ai\library\mistral\7b"), "mistral:7b", "model name"); Eq(Storage.OllamaName(@"registry.ollama.ai\ns\m\latest"), "ns/m:latest", "model name ns"); Eq(Storage.OllamaName(@"hf.co\u\m-GGUF\Q4"), "hf.co/u/m-GGUF:Q4", "model name hf");
        Eq(Paths.DataDir, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Uproot Data"), "portable data folder"); Ok(!Guard.SafePath(Paths.DataDir), "own data folder is protected");
        Directory.Delete(t, true);
    }
    static void MemoryRules()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), sys = Environment.SystemDirectory, me = Paths.Profile; var ms = new Signature { Status = "Valid", Org = "Microsoft Corporation", Company = "Microsoft" }; var none = new Signature { Status = "NotSigned", Company = "Foo" }; var blank = new Signature { Status = "NotSigned" };
        Func<string, string, string, Signature, bool, bool, Trust> j = (e, p, a, s, st, w) => Memory.Judge(e, p, a, s, st, w, new List<string>());
        Eq(j("svchost.exe", sys + "\\svchost.exe", "", ms, false, false), Trust.Windows, "real svchost"); Eq(j("svchost.exe", me + "\\AppData\\Roaming\\svchost.exe", "", none, false, false), Trust.Suspicious, "svchost outside Windows"); Eq(j("svchost.exe", @"C:\WindowsX\svchost.exe", "", ms, false, false), Trust.Suspicious, "lookalike Windows folder");
        Eq(j("scvhost.exe", @"C:\Foo\scvhost.exe", "", none, false, true), Trust.Suspicious, "misspelt svchost"); Eq(j("invoice.pdf.exe", @"C:\Foo\invoice.pdf.exe", "", none, false, true), Trust.Suspicious, "fake document"); Eq(j("foo.exe", @"C:\Foo\foo.exe", "", new Signature { Status = "HashMismatch", Org = "Foo" }, false, true), Trust.Suspicious, "changed after signing");
        Eq(j("mshta.exe", sys + "\\mshta.exe", "mshta.exe https://x.example/a.hta", ms, false, false), Trust.Suspicious, "script from the internet"); Eq(j("foo.exe", me + "\\AppData\\Roaming\\x\\foo.exe", "", blank, true, false), Trust.Suspicious, "unsigned, hidden, unnamed, starts with Windows");
        Eq(j("foo.exe", @"C:\Program Files\Foo\foo.exe", "", none, true, false), Trust.Unverified, "ordinary unsigned program is not called suspicious"); Eq(j("foo.exe", @"C:\Program Files\Foo\foo.exe", "", new Signature { Status = "Valid", Org = "Foo" }, true, false), Trust.Verified, "signed program");
        Eq(j("python.exe", @"C:\Python\python.exe", "python a.py", new Signature { Status = "Valid", Org = "Python" }, false, false), Trust.Unverified, "signature does not vouch for scripts"); Eq(j("foo.exe", @"C:\Foo\foo.exe", "", new Signature(), false, true), Trust.Unverified, "failed check is never verified"); Eq(j("foo.exe", "", "", new Signature(), false, true), Trust.Unverified, "unreadable path");
        Eq(Memory.ScriptOf("python \"C:\\a b\\run me.py\" --token abc"), @"C:\a b\run me.py", "script name"); Eq(Memory.ScriptOf("python -m http.server"), "http.server", "module"); Eq(Memory.ScriptOf("node --key secret"), "", "other arguments are never shown");
        Ok(Memory.OneApart("svchost", "svch0st") && Memory.OneApart("svchost", "svchosts") && !Memory.OneApart("svchost", "svchost") && !Memory.OneApart("explorer", "explore2d"), "one letter apart"); Eq(Memory.OrgOf("CN=x, O=\"Foo, Inc.\", C=US"), "Foo, Inc.", "publisher");
    }

    static void StartupRules()
    {
        Ok(Startup.IsOn(null) && Startup.IsOn(new byte[] { 2 }) && Startup.IsOn(new byte[] { 6 }) && !Startup.IsOn(new byte[] { 3 }) && !Startup.IsOn(new byte[] { 7 }), "on/off flag"); var off = Startup.NewFlag(new byte[] { 6, 0 }, false); Eq(off.Length, 12, "flag size"); Eq((int)off[0], 7, "off keeps the other bits"); Ok(BitConverter.ToInt64(off, 4) > 0, "off time"); Eq((int)Startup.NewFlag(off, true)[0], 6, "back to the original"); Eq((int)Startup.NewFlag(null, false)[0], 3, "off without a flag");
        Ok(Startup.Set(new StartupItem { Id = "x", Flags = "..\\..\\Run" }, false).StartsWith("Unexpected"), "only the flag keys"); Ok(Startup.Set(new StartupItem { Kind = StartKind.Task, Id = "\\a\" & calc" }, false).StartsWith("Unexpected"), "task name validated"); Ok(Startup.Set(new StartupItem { Kind = StartKind.Task, Id = @"\Microsoft\Windows\x" }, false).StartsWith("Unexpected"), "Windows tasks refused"); Ok(Startup.Set(new StartupItem { Kind = StartKind.Package, Id = "x" }, false).Length > 0, "Windows apps go to Settings");
        var sec = new StartupItem { Name = "SecurityHealth", Id = "SecurityHealth", Hive = "HKLM", Flags = "Run", Target = Environment.SystemDirectory + "\\SecurityHealthSystray.exe", Trust = Trust.Windows }; Startup.Advise(sec); var fake = new StartupItem { Name = "chrome", Target = @"C:\Windows\explorer.exe".Replace("explorer", "chrome"), Trust = Trust.Unverified }; Startup.Advise(fake); Ok(!fake.Hint.Contains("browser"), "an unverified file gets no friendly hint"); Ok(sec.Keep.Length > 0 && Startup.Set(sec, false) == sec.Keep, "Windows Security stays on");
        long g = 1L << 30; Func<CheckupFacts> good = () => new CheckupFacts { UptimeDays = 1, DiskFree = 500.0 * g, DiskTotal = 1000.0 * g, Memory = new MemoryState { Ram = 16 * g, RamFree = 8 * g, Limit = 20 * g, LimitFree = 10 * g } }; Func<CheckupFacts, string, Level> of = (f, a) => Checkup.Judge(f).Single(x => x.Area == a).Level;
        Ok(Checkup.Judge(good()).All(x => x.Level == Level.Good), "healthy PC needs nothing"); Eq(Checkup.Judge(good()).Count, 5, "five areas"); var c = good(); c.DiskFree = 50.0 * g; Eq(of(c, "Storage"), Level.First, "almost full"); c = good(); c.SafeToClear = 5 * g; Eq(of(c, "Storage"), Level.Worth, "safe to clear"); c = good(); c.Memory.RamFree = g; Eq(of(c, "Memory"), Level.First, "low memory");
        c = good(); c.UptimeDays = 15; Eq(of(c, "Restart"), Level.Worth, "restart"); c.RestartPending = true; Eq(of(c, "Restart"), Level.First, "restart pending"); c = good(); c.Suspicious = 1; Eq(Checkup.Judge(c)[0].Area, "Safety", "suspicious comes first"); c = good(); foreach (string a in new[] { "Storage", "Memory", "Startup", "Updates" }) { c.Failed.Add(a); Eq(of(c, a), Level.Worth, "a failed check is never good: " + a); }
    }
    // Reads the real list. The only thing written is an on/off flag for a made-up name that starts nothing, removed again at the end.
    static void StartupLive()
    {
        const string flags = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", name = "ZzUproot flag test"; var sw = Stopwatch.StartNew(); var l = Startup.List(Memory.Scan()); Console.WriteLine("  " + sw.ElapsedMilliseconds + " ms");
        foreach (var i in l) Console.WriteLine("  " + (i.On ? "on  " : "off ") + i.Advice + " | " + i.Name + " | " + i.Trust + " | " + Disk.Text(i.Memory) + " | " + i.From + " | " + i.Hint + " | " + i.Target.Replace(Paths.Profile, "~"));
        Ok(l.Count > 5, "found items"); Ok(l.Any(i => i.Kind == StartKind.Registry) && l.Any(i => i.Kind == StartKind.Folder) && l.Any(i => i.Kind == StartKind.Task) && l.Any(i => i.Kind == StartKind.Package), "all four sources"); Ok(l.Where(i => i.Trust == Trust.Windows).All(i => i.Advice != StartAdvice.CanTurnOff || i.Hint.Contains("missing")), "Windows items are never suggested");
        Func<Dictionary<string, string>> snap = () => { using (var k = Registry.CurrentUser.OpenSubKey(flags)) return k.GetValueNames().ToDictionary(n => n, n => BitConverter.ToString((byte[])k.GetValue(n))); }; var before = snap(); var t = new StartupItem { Name = name, Id = name, Flags = "Run" };
        try { Eq(Startup.Set(t, false), "", "turn off"); Ok(!t.On && snap()[name].StartsWith("03-"), "flag written"); Eq(Startup.Set(t, true), "", "turn on"); Ok(t.On && snap()[name] == "02-00-00-00-00-00-00-00-00-00-00-00", "flag restored"); if (!Uninstaller.IsAdmin) Eq(Startup.Set(new StartupItem { Id = name, Hive = "HKLM", Flags = "Run" }, false), "Needs administrator.", "all-users items need administrator"); }
        finally { using (var k = Registry.CurrentUser.OpenSubKey(flags, true)) k.DeleteValue(name, false); }
        var after = snap(); Ok(before.Count == after.Count && before.All(x => after[x.Key] == x.Value), "real startup settings unchanged");
    }

    // Only ever closes hold.exe, a copy of this test program that it starts itself.
    static void MemoryLive()
    {
        var sw = Stopwatch.StartNew(); string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "guard-test-mem"), exe = Path.Combine(dir, "hold.exe"); Directory.CreateDirectory(dir); File.Copy(typeof(Tests).Assembly.Location, exe, true);
        var held = Process.Start(new ProcessStartInfo(exe, "hold") { UseShellExecute = false, CreateNoWindow = true }); Process second = null;
        try
        {
            Thread.Sleep(1500); var l = Memory.Scan(); Console.WriteLine("  first scan " + sw.ElapsedMilliseconds + " ms"); sw.Restart(); l = Memory.Scan(); Console.WriteLine("  second scan " + sw.ElapsedMilliseconds + " ms");
            foreach (var g in l.Take(45)) Console.WriteLine("  " + (g.Suggested ? "* " : g.CanClose ? "  " : "# ") + Disk.Text(g.Total) + " (" + Disk.Text(g.Ram) + " RAM) | " + g.Trust + " | " + g.Name + " x" + g.Procs.Count + " | " + (g.Keep.Length > 0 ? g.Keep : g.Hint));
            Console.WriteLine("  -- worth checking"); foreach (var g in l.Where(x => x.Trust < Trust.Verified)) Console.WriteLine("  " + g.Trust + " | " + g.Name + " | " + g.Path.Replace(Paths.Profile, "~") + " | " + string.Join(" ", g.Why));
            foreach (var t in l.GroupBy(x => x.Trust)) Console.WriteLine("  " + t.Key + ": " + t.Count());
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows); int self = Process.GetCurrentProcess().Id;
            Ok(l.Sum(g => g.Procs.Count) > 50, "found processes"); Eq(l.SelectMany(g => g.Procs).Select(p => p.Pid).Distinct().Count(), l.Sum(g => g.Procs.Count), "each process counted once");
            foreach (string n in new[] { "csrss.exe", "lsass.exe", "svchost.exe", "explorer.exe", "dwm.exe", "winlogon.exe", "services.exe" }) { var g = l.Where(x => x.Exe.Equals(n, StringComparison.OrdinalIgnoreCase)).ToList(); Ok(g.Count > 0 && g.All(x => !x.CanClose && x.Trust == Trust.Windows), n + " is Windows and can't be closed"); foreach (var x in g) Ok(Memory.End(x).Length > 0, "End refuses " + n); }
            Ok(!l.Any(g => g.CanClose && g.Procs.Any(p => p.Pid == self)), "own process can't be closed"); Ok(l.Where(g => g.Suggested).All(g => g.CanClose && !g.Window && g.Trust == Trust.Verified), "suggestions are background, verified and closable");
            var h = l.Single(g => g.Path.Equals(exe, StringComparison.OrdinalIgnoreCase)); Ok(h.Total > 200L << 20, "memory measured: " + Disk.Text(h.Total)); Ok(h.CanClose && !h.Suggested && h.Trust != Trust.Verified, "test program: " + h.Trust);
            var stale = new Running { Path = h.Path, Procs = h.Procs.Select(p => new Proc { Pid = p.Pid, Path = p.Path, Started = p.Started - 1 }).ToList() }; Eq(Memory.End(stale), "", "stale entry"); Ok(!held.HasExited, "a reused process number is never closed");
            second = Process.Start(new ProcessStartInfo(exe, "hold") { UseShellExecute = false, CreateNoWindow = true });
            Ok(!Memory.Close(h, 500), "polite close leaves a program with no window running"); Ok(!held.HasExited, "still running"); Eq(Memory.End(h), "", "end"); Ok(held.WaitForExit(3000), "ended"); Ok(!second.HasExited, "a copy started after the scan is left alone");
            var m = Memory.State(); Ok(m.Ram > 0 && m.RamFree < m.Ram && m.Limit >= m.Ram && m.LimitFree < m.Limit, "memory totals"); Console.WriteLine("  RAM " + Disk.Text(m.Ram) + ", free " + Disk.Text(m.RamFree) + ", limit " + Disk.Text(m.Limit) + ", free " + Disk.Text(m.LimitFree));
            sw.Restart(); var d = Memory.Defender(exe); Console.WriteLine("  Defender: " + d.Item1 + " " + d.Item2 + " " + sw.ElapsedMilliseconds + " ms"); Ok(d.Item1 != false, "test program is clean");
        }
        finally { foreach (var p in new[] { held, second }) if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(3000); } Directory.Delete(dir, true); }
        Eq(Directory.GetFiles(Paths.DataDir, "check-*.txt").Length, 0, "no temporary lists left");
    }
    static void NewScans(string w)
    {
        var sw = Stopwatch.StartNew(); var apps = Inventory.Load();
        if (w == "space")
        {
            var l = Storage.Scan(apps, s => { }); foreach (var i in l) Console.WriteLine("  " + i.Group + " | " + Disk.Text(i.Size) + " | " + i.Type + " | " + i.Title + " | " + i.Detail.Replace(Paths.Profile, "~"));
            Ok(l.Count > 0, "found items"); Ok(!l.Any(i => i.Path.EndsWith("vhdx") && i.Action != Uproot.Clean.Tip), "virtual disks are tips only"); Ok(l.Where(i => i.Action == Uproot.Clean.UserFile || i.Action == Uproot.Clean.Dependencies).All(i => i.Group == StorageItem.Review && Guard.SafePath(i.Path)), "own files need review");
        }
        if (w == "get") { var l = Catalog.Load(); foreach (var s in l) Console.WriteLine("  " + (s.ForYou ? "* " : "  ") + s.Name + " - " + s.Why); Ok(!l.Any(s => s.Id == "7zip.7zip" || s.Id == "VideoLAN.VLC"), "installed apps left out"); var f = Catalog.Search("blender"); Ok(f.Any(s => s.Id == "BlenderFoundation.Blender"), "search works: " + f.Count); }
        if (w == "files") foreach (string n in new[] { "Ollama", "Steam", "7-Zip" }) { var a = apps.First(x => x.Name.StartsWith(n)); var l = Attached.List(a, apps); Console.WriteLine("  " + a.Name + ": " + l.Count + " rows, " + Attached.Total + " files"); foreach (var x in l.Where(x => x.Kind == Kind.Folder)) Console.WriteLine("    " + Disk.Text(x.Size) + "  " + x.Path.Replace(Paths.Profile, "~") + "  (" + x.Why + ")"); Ok(l.Any(x => x.Kind == Kind.File), n + " files listed"); }
        Console.WriteLine("  " + sw.ElapsedMilliseconds + " ms");
    }

    static void E2E()
    {
        string bk = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "backup-test"); if (Directory.Exists(bk)) Directory.Delete(bk, true);
        Clean(); string detail;
        try
        {
            Setup("cancel"); var a = Inventory.Load().Single(x => x.KeyName == "ZzUprootDummy");
            Eq(Uninstaller.Run(a, false, CancellationToken.None, out detail), Outcome.StillInstalled, "cancelled uninstall is not reported as removed");
            var before = Snapshot.Take(); Clean(); before = Snapshot.Take(); Setup("");
            var m = before.Compare(Snapshot.Take(), "x"); Ok(m.Programs.Count == 1 && m.Name.StartsWith("ZzUproot"), "monitor sees program: " + m.Name);
            foreach (string p in new[] { Inst, Data, Lnk }) Ok(m.Added.Any(l => l.Path == p), "monitor recorded " + p);
            a = Inventory.Load().Single(x => x.KeyName == "ZzUprootDummy");
            var sw = Stopwatch.StartNew(); Eq(Uninstaller.Run(a, false, CancellationToken.None, out detail), Outcome.Removed, "uninstall " + detail);
            Ok(sw.ElapsedMilliseconds > 1800, "waited for the helper process: " + sw.ElapsedMilliseconds + " ms");
            var l2 = Scanner.Scan(a, Inventory.Load());
            foreach (var l in l2) Console.WriteLine("  " + (l.Sure ? "[x] " : "[ ] ") + l.Kind + "  " + l.Display.Replace(Paths.Profile, "~") + "  (" + l.Why + ")");
            foreach (string p in new[] { Inst, Data, PubData, Lnk, @"Software\ZzUproot Dummy" }) Ok(l2.Any(l => l.Path == p && l.Sure), "found " + p);
            Ok(l2.Any(l => l.Kind == Kind.RegistryValue && l.ValueName == "ZzUproot \"Dummy\""), "found startup entry"); Ok(!l2.Any(l => l.Path == Near && l.Sure), "lookalike folder not ticked"); Ok(!l2.Any(l => l.Path == Vague && l.Sure), "vaguely named publisher folder not ticked");
            var twin = new InstalledApp { Name = "ZzUproot Dummy 2.0", Publisher = "ZzTestCorp Inc.", Hive = "HKCU", KeyPath = "x\\twin", Location = Inst };
            Ok(Scanner.Scan(a, new List<InstalledApp> { twin }).Count == 0, "nothing offered while another version shares the folder");
            foreach (var l in l2.Where(l => l.Sure)) Eq(Remover.Remove(l, bk), "", "remove " + l.Display);
            foreach (string p in new[] { Inst, Data, PubData }) Ok(!Directory.Exists(p), "gone " + p);
            Ok(Directory.Exists(Near), "lookalike folder untouched"); Ok(Directory.Exists(Vague), "vaguely named folder untouched"); Ok(!Reg.Exists("HKCU", @"Software\ZzUproot Dummy"), "key gone"); Ok(Reg.Exists("HKCU", Run), "Run key itself kept");
            var files = Directory.GetFiles(bk, "*.reg"); Eq(files.Length, 2, "registry backups");
            foreach (string f in files) Eq(Cmd.Run("reg.exe", "import \"" + f + "\" /reg:64", 20000).Item1, 0, "import " + f);
            Ok(Reg.Exists("HKCU", @"Software\ZzUproot Dummy"), "key restored");
            using (var k = Registry.CurrentUser.OpenSubKey(Run)) Eq(k.GetValue("ZzUproot \"Dummy\""), "\"" + Path.Combine(Inst, "DummyUninstall.exe") + "\" /tray", "startup value restored exactly");
            Eq(Remover.Remove(new Leftover { Kind = Kind.Folder, Path = Local }, bk), "Protected location", "remover refuses protected folder");
            string sd = Path.Combine(bk, "shred"); Directory.CreateDirectory(sd + "\\sub"); File.WriteAllBytes(sd + "\\sub\\a.bin", new byte[3000000]); Eq(Shredder.Shred(sd), "", "shred"); Ok(!Directory.Exists(sd), "shredded");
        }
        finally { Clean(); if (Directory.Exists(bk)) Directory.Delete(bk, true); }
        Ok(!Inventory.Load().Any(x => x.KeyName == "ZzUprootDummy"), "cleaned up");
    }

    // Pretends each real program was just uninstalled and checks nothing belonging to another one is ticked. Changes nothing.
    static void Audit()
    {
        var apps = Inventory.Load(); Console.WriteLine(apps.Count + " programs"); int items = 0; var o = new object();
        System.Threading.Tasks.Parallel.ForEach(apps, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, a =>
        {
            var others = apps.Where(x => x.Id != a.Id).ToList(); var l = Scanner.Scan(a, others);
            lock (o)
            {
                items += l.Count;
                foreach (var x in l)
                {
                    if (x.Kind == Kind.Folder) { Ok(!x.Sure || !(Directory.Exists(x.Path + "\\User Data") || Directory.Exists(x.Path + "\\Profiles") || Directory.Exists(x.Path + "\\steamapps")), a.Name + " ticks personal data in " + x.Path); Ok(Guard.SafePath(x.Path), a.Name + " unsafe " + x.Path); foreach (var b in others) Ok(b.Location == "" || !(Guard.Inside(b.Location, x.Path) || Guard.Inside(x.Path, b.Location)), a.Name + " touches " + b.Name); }
                    if (x.Sure && x.Kind != Kind.Shortcut && !(x.Kind == Kind.RegistryKey && x.Path == a.KeyPath)) Console.WriteLine("  " + a.Name + "  <-  " + x.Kind + " " + x.Display.Replace(Paths.Profile, "~") + "  (" + x.Why + ")");
                }
            }
        });
        Console.WriteLine(items + " candidate items");
    }

    static void Tools(string w)
    {
        var sw = Stopwatch.StartNew(); Action<string, int> say = (n, c) => { Console.WriteLine(n + ": " + c + " in " + sw.ElapsedMilliseconds + " ms"); sw.Restart(); };
        if (w == "store") { var l = StoreApps.Load(); say("Store apps", l.Count); Ok(l.Count > 0, "store"); }
        if (w == "upd") { var l = Updates.Load(); say("Updates", l.Count); foreach (var u in l.Take(5)) Console.WriteLine("  " + u.Name + " | " + u.Id + " | " + u.Current + " | " + u.Latest); }
        if (w == "rest") { var e = Extensions.Load(); say("Extensions", e.Count); Ok(!e.Any(x => x.Name.StartsWith("__MSG")), "extension names resolved"); say("Permissions", Permissions.Load().Count); var h = Health.Scan(Inventory.Load()); say("Health", h.Count); foreach (var g in h.GroupBy(x => x.Type)) Console.WriteLine("  " + g.Key + " " + g.Count()); foreach (var x in h.Where(x => x.Type != "Old installer").Take(12)) Console.WriteLine("  " + x.Type + ": " + x.Title + " | " + x.Detail.Replace(Paths.Profile, "~")); }
    }

    static int Main(string[] a)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (a[0] == "hold") { var b = new byte[250 << 20]; for (int i = 0; i < b.Length; i += 4096) b[i] = 1; Thread.Sleep(120000); GC.KeepAlive(b); return 0; }
        switch (a[0]) { case "unit": Unit(); MemoryRules(); StartupRules(); break; case "start": StartupLive(); break; case "mem": MemoryLive(); break; case "e2e": E2E(); break; case "guards": Guards(); break; case "space": case "get": case "files": NewScans(a[0]); break; case "audit": Audit(); break; case "tools": Tools(a[1]); break; case "setup": Clean(); Setup(""); break; case "clean": Clean(); break; }
        Console.WriteLine(a[0] + ": " + pass + " passed, " + fail + " failed"); return fail;
    }
}
