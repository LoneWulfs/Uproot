// What starts with Windows, and the checkup that gathers the most useful fixes in one place.
// Turning a startup item off sets the same on/off flag Task Manager uses. The item itself is never changed or deleted.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Uproot
{
    public enum StartKind { Registry, Folder, Task, Package }
    public enum StartAdvice { CheckFirst, CanTurnOff, YourChoice, KeepOn }

    public class StartupItem
    {
        public string Name = "", Id = "", Target = "", Args = "", Folder = "", Hint = "", Keep = "";     // Id = flag name or task path; Keep = why it can't be changed here
        public StartKind Kind; public string Hive = "HKCU", Flags = ""; public bool On = true, IsRunning; public long Memory;
        public Trust Trust = Trust.Unverified; public StartAdvice Advice = StartAdvice.YourChoice; public List<string> Why = new List<string>();
        public bool NeedsAdmin { get { return Hive == "HKLM"; } }
        public string From { get { return Kind == StartKind.Task ? "Scheduled task" : Kind == StartKind.Package ? "Windows app" : Kind == StartKind.Folder ? "Startup folder" : Hive == "HKLM" ? "Registry, all users" : "Registry, your account"; } }
    }

    public static class Startup
    {
        const string Cv = @"Software\Microsoft\Windows\CurrentVersion", Approved = Cv + @"\Explorer\StartupApproved\";
        const string Packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        // ---------- reading ----------
        static byte[] Flag(StartupItem i) { try { using (var k = Reg.Open(i.Hive, Approved + i.Flags)) return k == null ? null : k.GetValue(i.Id) as byte[]; } catch (Exception) { return null; } }
        /// Windows marks "off" with an odd first byte. No flag at all means on.
        public static bool IsOn(byte[] flag) { return flag == null || flag.Length == 0 || (flag[0] & 1) == 0; }

        static List<StartupItem> Registry_()
        {
            var l = new List<StartupItem>();
            foreach (var s in new[] { Tuple.Create("HKCU", Cv + @"\Run", "Run"), Tuple.Create("HKLM", Cv + @"\Run", "Run"), Tuple.Create("HKLM", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32") })
                using (var k = Reg.Open(s.Item1, s.Item2))
                    if (k != null) foreach (string n in k.GetValueNames())
                        {
                            string cmd = Convert.ToString(k.GetValue(n)); if (n.Length == 0 || cmd.Trim().Length == 0) continue;
                            var c = Cmd.Parse(cmd); l.Add(new StartupItem { Name = n, Id = n, Kind = StartKind.Registry, Hive = s.Item1, Flags = s.Item3, Target = Guard.Norm(c.Item1), Args = c.Item2 });
                        }
            return l;
        }
        static List<StartupItem> Folders()
        {
            var l = new List<StartupItem>(); dynamic shell = null;
            foreach (var s in new[] { Tuple.Create("HKCU", Environment.SpecialFolder.Startup), Tuple.Create("HKLM", Environment.SpecialFolder.CommonStartup) })
            {
                string dir = Paths.F(s.Item2); if (dir.Length == 0 || !Directory.Exists(dir)) continue;
                foreach (string f in Directory.GetFiles(dir))
                {
                    if (Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var i = new StartupItem { Name = Path.GetFileNameWithoutExtension(f), Id = Path.GetFileName(f), Kind = StartKind.Folder, Hive = s.Item1, Flags = "StartupFolder", Target = f };
                    if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                        try { if (shell == null) shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic x = shell.CreateShortcut(f); string t = x.TargetPath; if (t.Length > 0) { i.Target = Guard.Norm(t); i.Args = x.Arguments; } } catch (Exception) { }
                    l.Add(i);
                }
            }
            return l;
        }
        /// Tasks that run at sign-in or at boot. Windows' own tasks are left out.
        static List<StartupItem> Tasks()
        {
            var l = new List<StartupItem>();
            var r = Cmd.PowerShell("Get-ScheduledTask -ErrorAction SilentlyContinue|?{$_.TaskPath -notlike '\\Microsoft\\*' -and ($_.Triggers|?{$_.CimClass.CimClassName -match 'Logon|Boot'})}|%{$a=@($_.Actions)[0];'T|{0}|{1}|{2}|{3}' -f ($_.TaskPath+$_.TaskName),$_.State,$a.Execute,$a.Arguments}", 60000);
            foreach (string line in r.Item2.Split('\n'))
            {
                var c = line.Trim().Split(new[] { '|' }, 5); if (c.Length < 5 || c[0] != "T") continue;
                l.Add(new StartupItem { Name = Regex.Replace(c[1].Substring(c[1].LastIndexOf('\\') + 1), @"[-_ ]*(\{[0-9A-Fa-f-]{36}\}|S-1-5-[\d-]+)$", ""), Id = c[1], Kind = StartKind.Task, On = c[2] != "Disabled", Target = Guard.Norm(Cmd.Parse(c[3]).Item1), Args = c[4] });
            }
            return l;
        }
        static List<StartupItem> PackagedApps()
        {
            var l = new List<StartupItem>(); List<StoreApp> apps = null;
            foreach (string fam in Reg.Children("HKCU", Packages)) foreach (string t in Reg.Children("HKCU", Packages + "\\" + fam))
                {
                    object v; using (var k = Reg.Open("HKCU", Packages + "\\" + fam + "\\" + t)) v = k == null ? null : k.GetValue("State"); if (!(v is int)) continue;
                    if (apps == null) apps = StoreApps.Load(); int us = fam.LastIndexOf('_'); if (us < 1) continue; string id = fam.Substring(0, us);
                    var a = apps.FirstOrDefault(x => x.FullName.StartsWith(id + "_", StringComparison.OrdinalIgnoreCase));
                    l.Add(new StartupItem { Name = a != null ? a.Name : id.Substring(id.LastIndexOf('.') + 1), Id = fam, Kind = StartKind.Package, On = (int)v == 2 || (int)v == 4, Folder = a != null ? a.Folder : "", Trust = Trust.Verified, Keep = "This is a Windows app. Choose Windows Settings to turn it on or off." });
                }
            return l;
        }

        /// Program files that start with Windows and are turned on. Quick: tasks and Windows apps are left out.
        public static HashSet<string> EnabledTargets()
        {
            var h = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (var i in Registry_().Concat(Folders())) if (IsOn(Flag(i))) h.Add(i.Target); } catch (Exception) { }
            return h;
        }

        // ---------- advice ----------
        static HashSet<string> Set(params string[] s) { return new HashSet<string>(s, StringComparer.OrdinalIgnoreCase); }
        static readonly Tuple<HashSet<string>, StartAdvice, string>[] Hints = {
            Tuple.Create(Set("steam", "epicgameslauncher", "eadesktop", "ealauncher", "riotclientservices", "battle.net", "galaxyclient", "upc"), StartAdvice.CanTurnOff, "Game launcher. It opens by itself when you start a game."),
            Tuple.Create(Set("Docker Desktop"), StartAdvice.CanTurnOff, "Uses a lot of memory. Open it when you need containers."),
            Tuple.Create(Set("ollama", "ollama app", "lm studio"), StartAdvice.CanTurnOff, "Runs AI models on this PC. Open it when you need it."),
            Tuple.Create(Set("chrome", "msedge", "brave", "firefox", "opera"), StartAdvice.CanTurnOff, "Keeps the browser ready in the background. It opens normally without this."),
            Tuple.Create(Set("spotify", "videopad", "copilot", "cortana", "skype"), StartAdvice.CanTurnOff, "Works the same when you open it yourself."),
            Tuple.Create(Set("teams", "ms-teams", "slack", "discord", "whatsapp", "telegram", "zoom", "update"), StartAdvice.YourChoice, "Without this you won't get messages or calls until you open it."),
            Tuple.Create(Set("onedrive", "onedrivelauncher", "dropbox", "googledrivefs"), StartAdvice.YourChoice, "Without this, files sync only after you open it."),
            Tuple.Create(Set("securityhealthsystray"), StartAdvice.KeepOn, "Shows Windows Security warnings."),
            Tuple.Create(Set("rtkauduservice64", "rtkauduservice", "rthdvcpl", "igoswserver", "nvcontainer", "syntpenh", "etdctrl"), StartAdvice.KeepOn, "Belongs to a hardware driver, such as sound or touchpad."),
            Tuple.Create(Set("vgtray"), StartAdvice.YourChoice, "Riot's anti-cheat. Its games won't run without it until you turn it on and restart.") };
        static readonly Dictionary<string, string> PackageHints = new Dictionary<string, string> { { "whatsapp", "Without this you won't get messages or calls until you open it." }, { "teams", "Without this you won't get messages or calls until you open it." } };

        static readonly HashSet<string> Scripts = Set(".cmd", ".bat", ".vbs", ".ps1", ".js", ".py");

        public static void Advise(StartupItem i)
        {
            string n = Path.GetFileNameWithoutExtension(i.Target.Length > 0 ? i.Target : i.Name); var h = Hints.FirstOrDefault(x => x.Item1.Contains(n));
            if (i.Kind == StartKind.Package) { var p = PackageHints.FirstOrDefault(x => i.Id.IndexOf(x.Key, StringComparison.OrdinalIgnoreCase) >= 0); i.Hint = p.Value ?? "Opens this Windows app, or part of it, in the background."; return; }
            if (i.Trust == Trust.Suspicious) { i.Advice = StartAdvice.CheckFirst; i.Hint = "Look at Details before deciding. Turning it off stops it from starting again."; }
            else if (h != null && i.Trust >= Trust.Verified) { i.Advice = h.Item2; i.Hint = h.Item3; }
            else if (i.Target.Length > 0 && Path.IsPathRooted(i.Target) && !File.Exists(i.Target)) { i.Advice = StartAdvice.CanTurnOff; i.Hint = "Its file is missing, so this does nothing."; }
            else if (i.Trust == Trust.Windows) { i.Advice = StartAdvice.KeepOn; i.Hint = "Part of Windows."; }
            else if (Scripts.Contains(Path.GetExtension(i.Target))) i.Hint = "Runs a script. Keep it on only if you know what it does.";
            else i.Hint = i.Trust == Trust.Unverified ? "Its maker can't be confirmed. Keep it on only if you know what it does." : "Turn it off if you don't need it as soon as you sign in.";
            if (n.Equals("SecurityHealthSystray", StringComparison.OrdinalIgnoreCase)) i.Keep = "This shows Windows Security warnings, so Uproot leaves it on.";
        }

        /// running = the current Memory list, used for trust and for how much memory each item holds now.
        public static List<StartupItem> List(List<Running> running)
        {
            var l = new List<StartupItem>(); object o = new object(); Action<Func<List<StartupItem>>> add = f => { List<StartupItem> x; try { x = f(); } catch (Exception) { return; } lock (o) l.AddRange(x); };
            Parallel.Invoke(() => add(Registry_), () => add(Folders), () => add(Tasks), () => add(PackagedApps));
            Uproot.Memory.CheckSignatures(l.Select(i => i.Target).Where(t => t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)));
            string win = Paths.F(Environment.SpecialFolder.Windows);
            foreach (var i in l)
            {
                if (i.Kind == StartKind.Registry || i.Kind == StartKind.Folder) i.On = IsOn(Flag(i));
                bool script = Scripts.Contains(Path.GetExtension(i.Target)); string file = i.Target.Length > 0 ? Path.GetFileName(i.Target) : "";
                // Everything running from the item's own folder counts, because launchers often hand over to another file there.
                string dir = i.Kind == StartKind.Package ? i.Folder : i.Target.Length > 0 && Path.IsPathRooted(i.Target) ? Path.GetDirectoryName(i.Target) : "";
                bool wide = dir.Length > 0 && !Guard.Inside(dir, win) && (i.Kind == StartKind.Package || Guard.SafePath(dir)) && !script && i.Kind != StartKind.Folder | i.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                var mine = running.Where(g => script ? g.Script.Length > 0 && Path.GetFileName(g.Script).Equals(file, StringComparison.OrdinalIgnoreCase) : g.Path.Length > 0 && (g.Path.Equals(i.Target, StringComparison.OrdinalIgnoreCase) || wide && Guard.Inside(g.Path, dir))).ToList();
                i.IsRunning = mine.Count > 0; i.Memory = mine.Sum(g => g.Total);
                if (i.Kind == StartKind.Package) i.Why.Add("Installed as a Windows app package.");
                else if (script) i.Why.Add("This is a script, so there is no publisher to check.");
                else { var same = mine.FirstOrDefault(g => g.Path.Equals(i.Target, StringComparison.OrdinalIgnoreCase)); if (same != null) { i.Trust = same.Trust; i.Why.AddRange(same.Why); } else i.Trust = Uproot.Memory.Judge(file, i.Target, i.Args, Uproot.Memory.SigOf(i.Target), true, true, i.Why); }
                var s = Uproot.Memory.SigOf(i.Target); if (i.Kind == StartKind.Registry && Regex.IsMatch(i.Name, @"_[0-9A-F]{32}$")) i.Name = s.Valid && s.Description.Length > 0 ? s.Description : i.Name.Substring(0, i.Name.Length - 33) + " (" + file + ")";     // an unsigned file can't choose its own name
                Advise(i);
            }
            return l.OrderBy(i => i.On ? 0 : 1).ThenBy(i => i.Advice == StartAdvice.CheckFirst ? 0 : 1).ThenByDescending(i => i.Memory).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ---------- changing ----------
        /// The flag to write: Windows' own 12-byte format, with the time it was turned off.
        public static byte[] NewFlag(byte[] old, bool on)
        {
            var b = new byte[12]; byte first = old != null && old.Length > 0 && old[0] != 0 ? old[0] : (byte)2; b[0] = on ? (byte)(first & 0xFE) : (byte)(first | 1);
            if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4); return b;
        }
        /// Returns "" or what went wrong.
        public static string Set(StartupItem i, bool on)
        {
            if (i.Keep.Length > 0) return i.Keep;
            if (i.Kind == StartKind.Package) return "Change it in Windows Settings.";
            if (i.Kind == StartKind.Task)
            {
                if (!i.Id.StartsWith("\\") || i.Id.IndexOfAny(new[] { '"', '%', '\r', '\n' }) >= 0 || i.Id.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) return "Unexpected task name";
                var r = Cmd.Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Change /TN \"" + i.Id + "\" " + (on ? "/ENABLE" : "/DISABLE"), 20000);
                if (r.Item1 != 0) return Uninstaller.IsAdmin ? "Windows refused: " + r.Item2.Trim() : "Needs administrator."; i.On = on; return "";
            }
            if (!new[] { "Run", "Run32", "StartupFolder" }.Contains(i.Flags) || i.Id.Length == 0) return "Unexpected startup entry";
            try { using (var b = Reg.Base(i.Hive)) using (var k = b.CreateSubKey(Approved + i.Flags)) k.SetValue(i.Id, NewFlag(Flag(i), on), RegistryValueKind.Binary); }
            catch (Exception ex) { return ex is UnauthorizedAccessException || ex is System.Security.SecurityException ? "Needs administrator." : ex.Message; }
            if (IsOn(Flag(i)) != on) return "Windows didn't keep the change."; i.On = on; return "";
        }
    }

    // ---------- checkup ----------
    public enum Level { First, Worth, Good }
    public class Finding { public Level Level; public string Title = "", Detail = "", Gain = "", Page = "", Area = ""; }

    public class CheckupFacts
    {
        public double UptimeDays, DiskFree, DiskTotal; public bool RestartPending; public long SafeToClear, ToReview;
        public MemoryState Memory = new MemoryState(); public string Biggest = ""; public long BiggestSize, SuggestedMemory; public int Suspicious, StartupOn, StartupOff, Updates;
        public List<string> StartupNames = new List<string>(), Failed = new List<string>();
    }

    public static class Checkup
    {
        [DllImport("kernel32")] static extern ulong GetTickCount64();
        public static double UptimeDays() { return GetTickCount64() / 86400000.0; }
        public static bool RestartPending()
        {
            return Reg.Exists("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") || Reg.Exists("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        }
        static string N(int n, string one, string many) { return n + " " + (n == 1 ? one : many); }

        /// Turns facts into advice. A part that couldn't be checked is said so, never reported as good.
        public static List<Finding> Judge(CheckupFacts f)
        {
            var l = new List<Finding>(); Action<Level, string, string, string, string, string> add = (v, a, t, d, g, p) => l.Add(new Finding { Level = v, Area = a, Title = t, Detail = d, Gain = g, Page = p });
            Func<string, bool> ok = a => !f.Failed.Contains(a);
            foreach (string a in f.Failed) add(Level.Worth, a, a + " couldn't be checked", "Open its page to try again.", "", a == "Storage" ? "space" : a == "Memory" ? "mem" : a == "Startup" ? "start" : "upd");

            if (ok("Memory"))
            {
                if (f.Suspicious > 0) add(Level.First, "Safety", N(f.Suspicious, "running program looks", "running programs look") + " suspicious", "This isn't a virus scan. Look at Details, then scan the file.", "", "mem");
                var m = f.Memory; double over = m.Ram > 0 ? (m.Limit - m.LimitFree) / (double)m.Ram : 0; bool tight = m.LimitFree < m.Limit / 10 || m.RamFree < m.Ram / 10;
                string big = f.Biggest.Length > 0 ? " Largest you can close: " + f.Biggest + ", " + Disk.Text(f.BiggestSize) + "." : "";
                if (tight || over > 1.3) add(tight ? Level.First : Level.Worth, "Memory", tight ? "Memory is nearly full" : "Programs need more memory than this PC has", Disk.Text(m.RamFree) + " of " + Disk.Text(m.Ram) + " RAM is free." + big, f.SuggestedMemory > 0 ? "Up to " + Disk.Text(f.SuggestedMemory) : "", "mem");
                else add(Level.Good, "Memory", "Memory is fine", Disk.Text(m.RamFree) + " of " + Disk.Text(m.Ram) + " RAM is free.", "", "mem");
            }
            double share = f.DiskTotal > 0 ? f.DiskFree / f.DiskTotal : 1; string free = Disk.Text((long)f.DiskFree) + " of " + Disk.Text((long)f.DiskTotal) + " is free.";
            if (ok("Storage"))
            {
                string more = f.ToReview > 0 ? " Another " + Disk.Text(f.ToReview) + " is worth reviewing." : "";
                if (share < 0.1) add(Level.First, "Storage", "Your drive is almost full", free + more, f.SafeToClear > 0 ? "About " + Disk.Text(f.SafeToClear) : "", "space");
                else if (share < 0.2 || f.SafeToClear > 2L << 30) add(Level.Worth, "Storage", f.SafeToClear > 0 ? "Some storage is safe to clear" : "Your drive is getting full", free + more, f.SafeToClear > 0 ? "About " + Disk.Text(f.SafeToClear) : "", "space");
                else add(Level.Good, "Storage", "Storage is fine", free + more, "", "space");
            }
            if (f.RestartPending) add(Level.First, "Restart", "Windows is waiting for a restart", "A restart finishes installing updates and frees memory. Save your work first.", "", "");
            else if (f.UptimeDays >= 7) add(Level.Worth, "Restart", "Restart your PC", "It has been running for " + (int)f.UptimeDays + " days. Choose Restart, because Shut down doesn't fully reset Windows.", "", "");
            else add(Level.Good, "Restart", "Restarted recently", f.UptimeDays < 1 ? "Within the last day." : N((int)f.UptimeDays, "day", "days") + " ago.", "", "");
            if (ok("Startup"))
            {
                if (f.StartupOff > 0) add(Level.Worth, "Startup", N(f.StartupOff, "app doesn't", "apps don't") + " need to start with Windows", string.Join(", ", f.StartupNames.Take(5)) + (f.StartupNames.Count > 5 ? " and " + (f.StartupNames.Count - 5) + " more" : "") + ". You can still open them any time.", "Faster sign-in", "start");
                else add(Level.Good, "Startup", "Startup looks tidy", N(f.StartupOn, "item starts", "items start") + " with Windows.", "", "start");
            }
            if (ok("Updates"))
            {
                if (f.Updates > 0) add(Level.Worth, "Updates", N(f.Updates, "program has", "programs have") + " an update", "Updates fix security problems and bugs.", "", "upd"); else add(Level.Good, "Updates", "Programs are up to date", "winget found nothing to update.", "", "upd");
            }
            return l.OrderBy(x => x.Level).ToList();
        }
    }
}
