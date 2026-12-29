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
        switch (a[0]) { case "unit": Unit(); break; case "e2e": E2E(); break; case "guards": Guards(); break; case "space": case "get": case "files": NewScans(a[0]); break; case "audit": Audit(); break; case "tools": Tools(a[1]); break; case "setup": Clean(); Setup(""); break; case "clean": Clean(); break; }
        Console.WriteLine(a[0] + ": " + pass + " passed, " + fail + " failed"); return fail;
    }
}
