// Leftover scanner and remover, install monitor, history.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Uproot
{
    public enum Kind { Folder, File, Shortcut, RegistryKey, RegistryValue, Service, Task }

    public class Leftover
    {
        public Kind Kind; public string Path = "", Hive = "", ValueName = "", Why = "", App = "";
        public bool Sure; public long Size;
        public string Display
        {
            get
            {
                if (Kind == Kind.RegistryKey) return Hive + "\\" + Path;
                if (Kind == Kind.RegistryValue) return Hive + "\\" + Path + "  →  " + ValueName;
                return Path;
            }
        }
    }

    public static class Shortcuts
    {
        public static string Target(string lnk)
        {
            try
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                return Guard.Norm((string)sh.CreateShortcut(lnk).TargetPath);
            }
            catch (Exception) { return ""; }
        }
        public static IEnumerable<string> All()
        {
            foreach (string r in Paths.ShortcutRoots())
            {
                bool desk = r.EndsWith("Desktop", StringComparison.OrdinalIgnoreCase);
                foreach (string f in Files(r, "*.lnk", desk ? 0 : 5)) yield return f;
            }
        }
        public static List<string> Files(string dir, string pat, int depth)
        {
            var l = new List<string>();
            try { l.AddRange(Directory.GetFiles(dir, pat)); } catch (Exception) { return l; }
            if (depth > 0) try { foreach (string d in Directory.GetDirectories(dir)) l.AddRange(Files(d, pat, depth - 1)); } catch (Exception) { }
            return l;
        }
    }

    public static class Scanner
    {
        /// Finds what a program left behind. `others` = programs still installed; nothing they use is ever offered.
        public static List<Leftover> Scan(InstalledApp a, List<InstalledApp> others)
        {
            others = others.Where(o => o.Id != a.Id).ToList();
            var found = new List<Leftover>();
            string product = Names.Product(a.Name), brief = Names.ShortProduct(a.Name, a.Publisher), company = Names.Company(a.Publisher);
            bool twin = others.Any(o => Names.Product(o.Name) == product);   // another version is still installed
            var otherNames = new HashSet<string>(others.SelectMany(o => new[] { Names.Product(o.Name), Names.ShortProduct(o.Name, o.Publisher) }));
            var otherDirs = others.Where(o => o.Location.Length > 0).Select(o => o.Location).ToList();
            Func<string, bool> free = p => Guard.SafePath(p) && !otherDirs.Any(o => Guard.Inside(o, p) || Guard.Inside(p, o));
            Func<string, bool> match = n => { string s = Names.Squash(n), q = Names.Product(n); return s.Length >= 3 && (s == product || s == brief || q == product); };
            Action<Leftover> add = l => { l.App = a.Name; found.Add(l); };

            // 1. install folder
            if (a.Location.Length > 0 && Directory.Exists(a.Location) && free(a.Location))
            {
                bool named = match(Path.GetFileName(a.Location));
                add(new Leftover { Kind = Kind.Folder, Path = a.Location, Sure = (a.LocationCertain || named) && !Guard.Personal(a.Location), Why = a.LocationCertain ? "Install folder" : "Folder its files ran from" });
            }

            // 2. data folders named after the product
            if (!twin && product.Length >= 3 && !Guard.IsSharedName(product))
            {
                string exe = Names.Squash(Path.GetFileNameWithoutExtension(SafeName(Cmd.IconFile(a.IconSpec))));
                foreach (string root in Paths.AppRoots())
                    foreach (string d in Dirs(root))
                    {
                        string leaf = Path.GetFileName(d), sq = Names.Squash(leaf);
                        if (sq == product || Names.Product(leaf) == product)
                        {
                            if (free(d)) add(new Leftover { Kind = Kind.Folder, Path = d, Sure = product.Length >= 4 && !otherNames.Contains(sq), Why = "Named after the program" });
                        }
                        else if (company.Length >= 3 && (sq == company || Names.Company(leaf) == company))
                        {
                            foreach (string s in Dirs(d))
                                if (match(Path.GetFileName(s)) && !otherNames.Contains(Names.Squash(Path.GetFileName(s))) && free(s))
                                    add(new Leftover { Kind = Kind.Folder, Path = s, Sure = brief.Length >= 4, Why = "Program folder under its publisher" });
                        }
                        else if (sq.Length >= 4 && (sq == brief || sq == exe) && !otherNames.Contains(sq) && !Guard.IsSharedName(sq) && free(d))
                            add(new Leftover { Kind = Kind.Folder, Path = d, Sure = false, Why = "Similar name, please check" });
                    }
            }

            // tools often keep data in a dot-folder in the user profile, such as .ollama. It can hold downloads or settings, so never ticked.
            if (!twin && product.Length >= 4)
                foreach (string d in Dirs(Paths.Profile))
                    if (Path.GetFileName(d).StartsWith(".") && (Names.Squash(Path.GetFileName(d)) == product || Names.Squash(Path.GetFileName(d)) == brief) && free(d))
                        add(new Leftover { Kind = Kind.Folder, Path = d, Sure = false, Why = "Its data folder in your profile" });

            // 3. registry
            if (Reg.Exists(a.Hive, a.KeyPath)) add(new Leftover { Kind = Kind.RegistryKey, Hive = a.Hive, Path = a.KeyPath, Sure = true, Why = "Entry in the installed programs list" });
            if (!twin && product.Length >= 3)
                foreach (var r in new[] { new[] { "HKCU", "Software" }, new[] { "HKLM", "SOFTWARE" }, new[] { "HKLM", @"SOFTWARE\WOW6432Node" } })
                    foreach (string k in Reg.Children(r[0], r[1]))
                    {
                        string sq = Names.Squash(k), full = r[1] + "\\" + k;
                        if (sq == product && Guard.SafeKey(r[0], full))
                            add(new Leftover { Kind = Kind.RegistryKey, Hive = r[0], Path = full, Sure = product.Length >= 4 && !otherNames.Contains(sq), Why = "Program settings" });
                        else if (company.Length >= 3 && (sq == company || Names.Company(k) == company))
                            foreach (string s in Reg.Children(r[0], full))
                                if (match(s) && !otherNames.Contains(Names.Squash(s)) && Guard.SafeKey(r[0], full + "\\" + s))
                                    add(new Leftover { Kind = Kind.RegistryKey, Hive = r[0], Path = full + "\\" + s, Sure = brief.Length >= 4, Why = "Program settings under its publisher" });
                    }

            // 4. anything that still points into the install folder
            if (a.Location.Length > 0 && free(a.Location)) References(a.Location, add);

            // 5. what the install monitor recorded
            foreach (var m in MonitorLog.All().Where(m => m.Programs.Contains(a.Id, StringComparer.OrdinalIgnoreCase)))
                foreach (var l in m.Added)
                {
                    if (l.Kind == Kind.Folder && !(Directory.Exists(l.Path) && free(l.Path))) continue;
                    if ((l.Kind == Kind.Shortcut || l.Kind == Kind.File) && !(File.Exists(l.Path) && free(l.Path))) continue;
                    if (l.Kind == Kind.RegistryKey && !(Guard.SafeKey(l.Hive, l.Path) && Reg.Exists(l.Hive, l.Path))) continue;
                    if (l.Kind != Kind.Folder && l.Kind != Kind.Shortcut && l.Kind != Kind.File && l.Kind != Kind.RegistryKey) continue;
                    add(new Leftover { Kind = l.Kind, Path = l.Path, Hive = l.Hive, Sure = false, Why = "Appeared during its monitored install" });
                }
            return Tidy(found);
        }

        static string SafeName(string p) { try { return Path.GetFileName(p); } catch (Exception) { return ""; } }

        /// Merge duplicates and drop items already covered by a listed parent.
        static List<Leftover> Tidy(List<Leftover> l)
        {
            var o = l.GroupBy(x => x.Kind + "|" + x.Display.ToLowerInvariant()).Select(g => g.OrderByDescending(x => x.Sure).First()).ToList();
            var dirs = o.Where(x => x.Kind == Kind.Folder).ToList();
            var keys = o.Where(x => x.Kind == Kind.RegistryKey).ToList();
            o.RemoveAll(x => (x.Kind == Kind.Folder || x.Kind == Kind.File || x.Kind == Kind.Shortcut) && dirs.Any(d => d != x && (d.Sure || !x.Sure) && Guard.Inside(x.Path, d.Path)));
            o.RemoveAll(x => x.Kind == Kind.RegistryKey && keys.Any(k => k != x && k.Hive == x.Hive && (k.Sure || !x.Sure) && Guard.Inside(x.Path, k.Path)));
            foreach (var x in o)
            {
                if (x.Kind == Kind.Folder || x.Kind == Kind.File) x.Size = Disk.Size(x.Path);
                if (x.Kind == Kind.Folder && HoldsUserData(x.Path)) { x.Sure = false; x.Why = "May hold your profiles, saves or projects"; }
            }
            return o.OrderByDescending(x => x.Sure).ThenBy(x => x.Kind).ThenBy(x => x.Display).ToList();
        }

        static readonly HashSet<string> Mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "User Data", "Profiles", "Saved Games", "Saves", "SaveGames", "Projects", "Backup", "Backups", "steamapps", "models", "vms", "Workspaces", "Documents", "Recordings", "Library" };
        /// Browser profiles, game saves and similar, up to two levels down. Never ticked automatically.
        public static bool HoldsUserData(string dir)
        {
            return Mine.Contains(Path.GetFileName(dir)) || Dirs(dir).Any(d => Mine.Contains(Path.GetFileName(d)) || Dirs(d).Any(e => Mine.Contains(Path.GetFileName(e))));
        }

        public static string[] Dirs(string p) { try { return Directory.GetDirectories(p); } catch (Exception) { return new string[0]; } }

        public static bool Mentions(string text, string dir)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(dir)) return false;
            return Environment.ExpandEnvironmentVariables(text).IndexOf(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static void References(string dir, Action<Leftover> add)
        {
            foreach (string f in Shortcuts.All())
                if (Guard.Inside(Shortcuts.Target(f), dir)) add(new Leftover { Kind = Kind.Shortcut, Path = f, Sure = true, Why = "Shortcut to the program" });

            const string cv = @"Microsoft\Windows\CurrentVersion\";
            foreach (var r in new[] { new[] { "HKCU", @"Software\" }, new[] { "HKLM", @"SOFTWARE\" }, new[] { "HKLM", @"SOFTWARE\WOW6432Node\" } })
            {
                foreach (string run in new[] { "Run", "RunOnce" }) Values(r[0], r[1] + cv + run, dir, "Starts with Windows", add);
                foreach (string k in Reg.Children(r[0], r[1] + cv + "App Paths"))
                    using (var key = Reg.Open(r[0], r[1] + cv + "App Paths\\" + k))
                        if (key != null && Guard.Inside(Guard.Norm(Convert.ToString(key.GetValue(""))), dir))
                            add(new Leftover { Kind = Kind.RegistryKey, Hive = r[0], Path = r[1] + cv + "App Paths\\" + k, Sure = true, Why = "Command shortcut for the program" });
            }
            Values("HKLM", @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules", dir, "Firewall rule", add);

            foreach (string s in Reg.Children("HKLM", @"SYSTEM\CurrentControlSet\Services"))
                using (var k = Reg.Open("HKLM", @"SYSTEM\CurrentControlSet\Services\" + s))
                    if (k != null && Mentions(Convert.ToString(k.GetValue("ImagePath", "")), dir))
                        add(new Leftover { Kind = Kind.Service, Path = s, Sure = true, Why = "Background service" });
            try
            {
                dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")); svc.Connect();
                Tasks(svc.GetFolder("\\"), dir, add);
            }
            catch (Exception) { /* task scheduler unavailable */ }
        }

        static void Tasks(dynamic folder, string dir, Action<Leftover> add)
        {
            foreach (dynamic t in folder.GetTasks(1))
                try { if (Mentions((string)t.Xml, dir)) add(new Leftover { Kind = Kind.Task, Path = (string)t.Path, Sure = true, Why = "Scheduled task" }); } catch (Exception) { }
            foreach (dynamic f in folder.GetFolders(0))
                try { if (!((string)f.Path).StartsWith(@"\Microsoft\Windows", StringComparison.OrdinalIgnoreCase)) Tasks(f, dir, add); } catch (Exception) { }
        }

        static void Values(string hive, string path, string dir, string why, Action<Leftover> add)
        {
            using (var k = Reg.Open(hive, path))
            {
                if (k == null) return;
                foreach (string v in k.GetValueNames())
                    if (Mentions(Convert.ToString(k.GetValue(v)), dir)) add(new Leftover { Kind = Kind.RegistryValue, Hive = hive, Path = path, ValueName = v, Sure = true, Why = why });
            }
        }
    }

    public static class Remover
    {
        /// Returns "" on success, otherwise the reason. Files are recycled; registry items are exported to backupDir first.
        public static string Remove(Leftover l, string backupDir)
        {
            try
            {
                switch (l.Kind)
                {
                    case Kind.Folder: case Kind.File: case Kind.Shortcut:
                        if (!Guard.SafePath(l.Path)) return "Protected location";
                        if (!File.Exists(l.Path) && !Directory.Exists(l.Path)) return "";
                        return Native.Recycle(l.Path) ? "" : (Uninstaller.IsAdmin ? "In use, or not allowed. Close the program and try again." : "In use, or needs administrator");
                    case Kind.RegistryKey:
                        if (!Guard.SafeKey(l.Hive, l.Path)) return "Protected key";
                        if (!Reg.Exists(l.Hive, l.Path)) return "";
                        if (!ExportKey(l.Hive + "\\" + l.Path, backupDir)) return "Backup failed, so it was not removed";
                        using (var b = Reg.Base(l.Hive)) b.DeleteSubKeyTree(l.Path, false);
                        return Reg.Exists(l.Hive, l.Path) ? "Could not be removed" : "";
                    case Kind.RegistryValue:
                        using (var k = Reg.Open(l.Hive, l.Path, true))
                        {
                            if (k == null || !k.GetValueNames().Contains(l.ValueName)) return "";
                            string text = ValueText(k, l.ValueName);
                            if (text == null) return "Unsupported value type, so it was not removed";
                            File.WriteAllText(NewFile(backupDir), "Windows Registry Editor Version 5.00\r\n\r\n[" + LongHive(l.Hive) + "\\" + l.Path + "]\r\n" + text + "\r\n", Encoding.Unicode);
                            k.DeleteValue(l.ValueName, false);
                        }
                        return "";
                    case Kind.Service:
                        if (!Uninstaller.IsAdmin) return "Needs administrator";
                        if (!Regex.IsMatch(l.Path, @"^[^""\\/]+$")) return "Unexpected service name";
                        if (!ExportKey(@"HKLM\SYSTEM\CurrentControlSet\Services\" + l.Path, backupDir)) return "Backup failed, so it was not removed";
                        Cmd.Run("sc.exe", "stop \"" + l.Path + "\"", 20000);
                        var r = Cmd.Run("sc.exe", "delete \"" + l.Path + "\"", 20000);
                        return r.Item1 == 0 ? "" : "Windows refused (code " + r.Item1 + ")";
                    case Kind.Task:
                        dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")); svc.Connect();
                        int cut = l.Path.LastIndexOf('\\');
                        dynamic f = svc.GetFolder(cut <= 0 ? "\\" : l.Path.Substring(0, cut));
                        string xml = f.GetTask(l.Path.Substring(cut + 1)).Xml;
                        File.WriteAllText(System.IO.Path.ChangeExtension(NewFile(backupDir), ".task.xml"), xml, Encoding.Unicode);
                        f.DeleteTask(l.Path.Substring(cut + 1), 0);
                        return "";
                }
                return "Unknown item";
            }
            catch (UnauthorizedAccessException) { return "Needs administrator"; }
            catch (System.Security.SecurityException) { return "Needs administrator"; }
            catch (Exception ex) { return ex.Message; }
        }

        static string LongHive(string h) { return h == "HKCU" ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE"; }
        static string NewFile(string dir)
        {
            Directory.CreateDirectory(dir);
            int i = 1; string f; do f = Path.Combine(dir, (i++).ToString("000") + ".reg"); while (File.Exists(f)); return f;
        }
        static bool ExportKey(string key, string dir)
        {
            string f = NewFile(dir);
            var r = Cmd.Run("reg.exe", "export \"" + key + "\" \"" + f + "\" /y /reg:64", 60000);
            return r.Item1 == 0 && File.Exists(f) && new FileInfo(f).Length > 0;
        }
        static string ValueText(RegistryKey k, string name)
        {
            string n = name == "" ? "@" : "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            object v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            var kind = k.GetValueKind(name);
            if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString)
                return n + "=hex(" + (kind == RegistryValueKind.String ? "1" : "2") + "):" + string.Join(",", Encoding.Unicode.GetBytes((string)v + "\0").Select(b => b.ToString("x2")));
            return null;
        }
    }

    // ---------- install monitor ----------
    public class MonitorLog
    {
        public string Name = "", File_ = ""; public DateTime When; public List<string> Programs = new List<string>(); public List<Leftover> Added = new List<Leftover>();
        static string Dir { get { string d = Paths.Data("Monitor"); Directory.CreateDirectory(d); return d; } }
        public static List<MonitorLog> All()
        {
            var l = new List<MonitorLog>();
            foreach (string f in Shortcuts.Files(Dir, "*.json", 0)) { var m = Json.Load<MonitorLog>(f); if (m.Name.Length > 0) { m.File_ = f; l.Add(m); } }
            return l.OrderByDescending(m => m.When).ToList();
        }
        public void Save() { File_ = Path.Combine(Dir, When.ToString("yyyyMMdd-HHmmss") + ".json"); Json.Save(File_, this); }
    }

    public class Snapshot
    {
        readonly HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static Snapshot Take()
        {
            var s = new Snapshot();
            string temp = Guard.Norm(Path.GetTempPath());
            foreach (string r in Paths.AppRoots())
                foreach (string d in Scanner.Dirs(r))
                {
                    if (Guard.Inside(d, temp) || Guard.Inside(d, Paths.DataDir)) continue;
                    s.set.Add("D|" + d);
                    foreach (string e in Scanner.Dirs(d)) s.set.Add("D|" + e);
                }
            foreach (string f in Shortcuts.All()) s.set.Add("L|" + f);
            foreach (var r in new[] { new[] { "HKCU", "Software" }, new[] { "HKLM", "SOFTWARE" }, new[] { "HKLM", @"SOFTWARE\WOW6432Node" } })
                foreach (string k in Reg.Children(r[0], r[1]))
                {
                    if (k.Equals("Classes", StringComparison.OrdinalIgnoreCase) || k.Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)) continue;
                    s.set.Add("K|" + r[0] + "|" + r[1] + "\\" + k);
                    foreach (string e in Reg.Children(r[0], r[1] + "\\" + k)) s.set.Add("K|" + r[0] + "|" + r[1] + "\\" + k + "\\" + e);
                }
            foreach (var r in Inventory.Roots)
                foreach (string k in Reg.Children(r[0], r[1])) s.set.Add("U|" + r[0] + "\\" + r[1] + "\\" + k);
            return s;
        }
        public MonitorLog Compare(Snapshot after, string fallbackName)
        {
            var m = new MonitorLog { When = DateTime.Now };
            var add = after.set.Where(x => !set.Contains(x)).ToList();
            foreach (string x in add)
            {
                var p = x.Split('|');
                if (p[0] == "U") { m.Programs.Add(p[1]); continue; }
                string parent = x.Substring(0, x.LastIndexOf('\\'));
                if (add.Contains(parent, StringComparer.OrdinalIgnoreCase)) continue;   // parent is new too, list only that
                if (p[0] == "D") m.Added.Add(new Leftover { Kind = Kind.Folder, Path = p[1] });
                if (p[0] == "L") m.Added.Add(new Leftover { Kind = Kind.Shortcut, Path = p[1] });
                if (p[0] == "K") m.Added.Add(new Leftover { Kind = Kind.RegistryKey, Hive = p[1], Path = p[2] });
            }
            var names = Inventory.Load().Where(a => m.Programs.Contains(a.Id, StringComparer.OrdinalIgnoreCase)).ToList();
            m.Programs = names.Select(a => a.Id).ToList();
            m.Name = names.Count > 0 ? string.Join(", ", names.Select(a => a.Name)) : fallbackName;
            return m;
        }
    }

    // ---------- history ----------
    public class HistoryItem
    {
        public string Name = "", Version = "", Result = "", Backup = ""; public DateTime When; public long Freed; public int Items;
        static readonly object gate = new object();
        static string FileName { get { return Paths.Data("history.json"); } }
        public static List<HistoryItem> All() { lock (gate) return Json.Load<List<HistoryItem>>(FileName); }
        public static void Add(HistoryItem h) { lock (gate) { var l = Json.Load<List<HistoryItem>>(FileName); l.Insert(0, h); Json.Save(FileName, l.Take(1000).ToList()); } }
    }
}
