// Uproot engine: installed-program inventory, safety guards, running uninstallers.
// Written for the C# 5 compiler that ships with Windows (no SDK needed).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Uproot
{
    public class InstalledApp
    {
        public string Name = "", Publisher = "", Version = "", UninstallString = "", QuietString = "", IconSpec = "";
        public string Location = "";
        public bool LocationCertain;      // true when the installer recorded it, false when we inferred it
        public DateTime? Installed, LastUsed;
        public long Size;
        public bool IsMsi, Bundled;
        public string Hive = "", KeyPath = "";
        public string KeyName { get { return KeyPath.Substring(KeyPath.LastIndexOf('\\') + 1); } }
        public string Id { get { return Hive + "\\" + KeyPath; } }
    }

    public static class Reg
    {
        public static RegistryKey Base(string hive)
        {
            return RegistryKey.OpenBaseKey(hive == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
        }
        public static RegistryKey Open(string hive, string path, bool write = false)
        {
            try { using (var b = Base(hive)) return b.OpenSubKey(path, write); }
            catch (Exception) { if (write) throw; return null; }
        }
        public static bool Exists(string hive, string path)
        {
            using (var k = Open(hive, path)) return k != null;
        }
        public static string[] Children(string hive, string path)
        {
            try { using (var k = Open(hive, path)) return k == null ? new string[0] : k.GetSubKeyNames(); }
            catch (Exception) { return new string[0]; }
        }
    }

    public static class Json
    {
        static JavaScriptSerializer S() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 }; }
        public static string Write(object o) { return S().Serialize(o); }
        public static T Read<T>(string s) { return S().Deserialize<T>(s); }
        public static T Load<T>(string file) where T : class, new()
        {
            try { return File.Exists(file) ? (Read<T>(File.ReadAllText(file)) ?? new T()) : new T(); }
            catch (Exception) { return new T(); }
        }
        public static void Save(string file, object o)
        {
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, Write(o));
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }
    }

    public static class Paths
    {
        /// Portable: history, logs and backups live beside the .exe. Falls back to AppData where that folder is read-only.
        public static string DataDir = FindDataDir();
        static string FindDataDir()
        {
            string beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Uproot Data");
            try
            {
                Directory.CreateDirectory(beside); string probe = Path.Combine(beside, "." + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, ""); File.Delete(probe); return beside;
            }
            catch (Exception) { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uproot"); }
        }
        public static string Data(string name) { Directory.CreateDirectory(DataDir); return Path.Combine(DataDir, name); }
        public static string Backups { get { string d = Data("Backups"); Directory.CreateDirectory(d); return d; } }

        public static string F(Environment.SpecialFolder f) { return Environment.GetFolderPath(f); }
        public static string Profile { get { return F(Environment.SpecialFolder.UserProfile); } }
        public static string LocalLow { get { return Path.Combine(Profile, "AppData", "LocalLow"); } }

        /// Folders whose direct children are normally one product or one vendor.
        public static List<string> AppRoots()
        {
            string local = F(Environment.SpecialFolder.LocalApplicationData);
            return new[] {
                F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
                F(Environment.SpecialFolder.CommonApplicationData), local, Path.Combine(local, "Programs"),
                F(Environment.SpecialFolder.ApplicationData), LocalLow
            }.Where(p => p.Length > 0 && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        public static List<string> ShortcutRoots()
        {
            return new[] {
                F(Environment.SpecialFolder.StartMenu), F(Environment.SpecialFolder.CommonStartMenu),
                F(Environment.SpecialFolder.DesktopDirectory), F(Environment.SpecialFolder.CommonDesktopDirectory)
            }.Where(p => p.Length > 0 && Directory.Exists(p)).ToList();
        }
    }

    /// Everything destructive goes through these checks.
    public static class Guard
    {
        static readonly HashSet<string> Shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "microsoft","windows","google","adobe","intel","nvidia","nvidiacorporation","amd","dell","hp","lenovo","asus","apple","mozilla",
            "oracle","java","javasoft","python","common","commonfiles","packages","packagecache","temp","programs","programdata","system","system32",
            "drivers","classes","policies","wow6432node","clients","registeredapplications","odbc","microsoftshared","windowsapps",
            "windowsdefender","windowsnt","internetexplorer","dotnet","referenceassemblies","msbuild","modifiablewindowsapps","khronos",
            "crashdumps","connecteddevicesplatform","virtualstore","history","desktop","startmenu","publishers","comms","openssh","software","ssh",
            "setup","installer","install","update","updates","updater","launcher","cache","data","app","application","applications","tools","driver","shared","local","user","users"
        };
        public static bool IsSharedName(string n) { return Shared.Contains(Names.Squash(n)); }

        public static string Norm(string p)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(p)) return "";
                p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
                if (p.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(p)) return "";
                p = Path.GetFullPath(p);
                return p.Length > 3 ? p.TrimEnd('\\') : p;
            }
            catch (Exception) { return ""; }
        }
        public static bool Inside(string child, string parent)   // same folder counts as inside
        {
            if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent)) return false;
            return (child.TrimEnd('\\') + "\\").StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static List<string> _special;
        static List<string> Special()
        {
            if (_special != null) return _special;
            var l = new List<string>();
            foreach (Environment.SpecialFolder f in Enum.GetValues(typeof(Environment.SpecialFolder)))
            {
                string p = Norm(Paths.F(f)); if (p.Length > 0) l.Add(p);
            }
            foreach (string s in new[] { "Downloads", "OneDrive", "AppData", @"AppData\LocalLow", "Saved Games", "Contacts", "Links", ".ssh", @"AppData\Local\Programs", @"AppData\Local\Temp", @"AppData\Local\Packages" })
                l.Add(Path.Combine(Paths.Profile, s));
            foreach (string v in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer", "PUBLIC" })
            {
                string p = Norm(Environment.GetEnvironmentVariable(v)); if (p.Length > 0) l.Add(p);
            }
            return _special = l.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// False for drive roots, system folders, personal folders, and any parent of those.
        public static bool SafePath(string path)
        {
            string p = Norm(path);
            if (p.Length < 4 || p.StartsWith(@"\\")) return false;
            if (p.IndexOf('\\', 3) < 0 && File.Exists(p)) return false;          // files in a drive root (pagefile.sys...)
            if (Inside(p, Norm(Paths.F(Environment.SpecialFolder.Windows)))) return false;
            if (Special().Any(s => Inside(s, p))) return false;                  // is, or contains, a special folder
            if (Inside(Norm(AppDomain.CurrentDomain.BaseDirectory), p) || Inside(p, Paths.DataDir)) return false;
            string sys = p.Substring(0, 3);
            foreach (string s in new[] { "$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "EFI" })
                if (Inside(p, sys + s)) return false;
            string leaf = Path.GetFileName(p), parent = Path.GetDirectoryName(p);
            if (IsSharedName(leaf) && Paths.AppRoots().Any(r => string.Equals(r, parent, StringComparison.OrdinalIgnoreCase))) return false;
            foreach (string pf in new[] { Paths.F(Environment.SpecialFolder.ProgramFiles), Paths.F(Environment.SpecialFolder.ProgramFilesX86) })
                if (pf.Length > 0 && (Inside(p, Path.Combine(pf, "WindowsApps")) || Inside(p, Path.Combine(pf, @"Common Files\Microsoft Shared")))) return false;
            return true;
        }

        /// Personal folders: allowed, but never ticked automatically.
        public static bool Personal(string path)
        {
            string p = Norm(path);
            return new[] { Paths.F(Environment.SpecialFolder.MyDocuments), Paths.F(Environment.SpecialFolder.DesktopDirectory),
                Paths.F(Environment.SpecialFolder.MyPictures), Paths.F(Environment.SpecialFolder.MyVideos), Paths.F(Environment.SpecialFolder.MyMusic),
                Path.Combine(Paths.Profile, "Downloads") }.Any(r => r.Length > 0 && Inside(p, r));
        }

        public static bool SafeKey(string hive, string path)
        {
            var s = path.Split('\\').Where(x => x.Length > 0).ToArray();
            if (s.Length < 2 || !s[0].Equals("Software", StringComparison.OrdinalIgnoreCase)) return false;
            int i = s[1].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (s.Length <= i) return false;
            string rest = string.Join("\\", s.Skip(i)).ToLowerInvariant();
            foreach (string ok in new[] { @"microsoft\windows\currentversion\uninstall\", @"microsoft\windows\currentversion\app paths\" })
                if (rest.StartsWith(ok)) return rest.Length > ok.Length && rest.IndexOf('\\', ok.Length) < 0;
            if (s[i].Equals("Microsoft", StringComparison.OrdinalIgnoreCase) || s[i].Equals("Classes", StringComparison.OrdinalIgnoreCase)
                || s[i].Equals("Policies", StringComparison.OrdinalIgnoreCase)) return false;
            return s.Length > i + 1 || !IsSharedName(s[i]);
        }
    }

    public static class Names
    {
        public static string Squash(string s) { return Regex.Replace((s ?? "").ToLowerInvariant(), @"[^\p{L}\p{Nd}]", ""); }

        /// "Foo Player 3.2.1 (64-bit)" -> "fooplayer"
        public static string Product(string name)
        {
            string s = " " + (name ?? "") + " ";
            s = Regex.Replace(s, @"\([^)]*\)|\[[^\]]*\]", " ");
            s = Regex.Replace(s, @"\b(x64|x86|amd64|arm64|64[- ]?bit|32[- ]?bit|version|edition)\b", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"(?<=\s|-|_)v?\d+(\.\d+)+\S*", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s(19|20)\d\d(?=\s)", " ");
            return Squash(s);
        }
        public static string Company(string pub)
        {
            string s = Regex.Replace(pub ?? "", @"\b(inc|llc|ltd|limited|gmbh|corp|corporation|co|company|s\.?r\.?o|b\.?v|pty|team|the|software foundation)\b\.?", " ", RegexOptions.IgnoreCase);
            return Squash(s);
        }
        /// Product name without a leading company word: "Mozilla Firefox" -> "firefox"
        public static string ShortProduct(string name, string pub)
        {
            string p = Product(name), c = Company(pub);
            return c.Length > 2 && p.StartsWith(c) && p.Length - c.Length >= 3 ? p.Substring(c.Length) : p;
        }
    }

    public static class Inventory
    {
        const string U = @"Microsoft\Windows\CurrentVersion\Uninstall";
        public static readonly string[][] Roots = {
            new[] { "HKLM", @"SOFTWARE\" + U }, new[] { "HKLM", @"SOFTWARE\WOW6432Node\" + U }, new[] { "HKCU", @"SOFTWARE\" + U }
        };

        public static List<InstalledApp> Load()
        {
            var list = new List<InstalledApp>();
            foreach (var r in Roots)
                foreach (string sub in Reg.Children(r[0], r[1]))
                {
                    try { var a = Read(r[0], r[1] + "\\" + sub); if (a != null) list.Add(a); }
                    catch (Exception) { /* one unreadable entry must not hide the rest */ }
                }
            var used = Usage();
            var bundled = new HashSet<string>(MonitorLog.All().Where(m => m.Programs.Count > 1).SelectMany(m => m.Programs), StringComparer.OrdinalIgnoreCase);
            foreach (var a in list)
            {
                if (a.Location.Length > 0)
                    foreach (var u in used)
                        if (Guard.Inside(u.Key, a.Location) && (a.LastUsed == null || u.Value > a.LastUsed)) a.LastUsed = u.Value;
                a.Bundled = bundled.Contains(a.Id);
            }
            return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static string Str(RegistryKey k, string n) { return Convert.ToString(k.GetValue(n, "")).Trim(); }

        public static InstalledApp Read(string hive, string path)
        {
            using (var k = Reg.Open(hive, path))
            {
                if (k == null) return null;
                string name = Str(k, "DisplayName");
                if (name.Length == 0 || Str(k, "SystemComponent") == "1" || Str(k, "ParentKeyName").Length > 0) return null;
                if (Regex.IsMatch(Str(k, "ReleaseType"), "Update|Hotfix", RegexOptions.IgnoreCase)) return null;
                var a = new InstalledApp
                {
                    Name = name, Publisher = Str(k, "Publisher"), Version = Str(k, "DisplayVersion"), Hive = hive, KeyPath = path,
                    UninstallString = Str(k, "UninstallString"), QuietString = Str(k, "QuietUninstallString"), IconSpec = Str(k, "DisplayIcon"),
                    IsMsi = Str(k, "WindowsInstaller") == "1"
                };
                long kb; if (long.TryParse(Str(k, "EstimatedSize"), out kb) && kb > 0) a.Size = kb * 1024;
                DateTime d;
                if (DateTime.TryParseExact(Str(k, "InstallDate"), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out d)) a.Installed = d;
                string loc = Guard.Norm(Str(k, "InstallLocation"));
                if (loc.Length > 0 && Guard.SafePath(loc)) { a.Location = loc; a.LocationCertain = true; }
                else a.Location = Infer(a);
                if (a.Installed == null && a.Location.Length > 0 && Directory.Exists(a.Location))
                    try { a.Installed = Directory.GetCreationTime(a.Location).Date; } catch (Exception) { }
                return a;
            }
        }

        static string Infer(InstalledApp a)
        {
            foreach (string c in new[] { Cmd.IconFile(a.IconSpec), a.IsMsi ? "" : Cmd.Parse(a.UninstallString).Item1 })
            {
                string f = Guard.Norm(c);
                if (f.Length == 0 || Path.GetFileName(f).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = Path.GetDirectoryName(f);
                if (string.IsNullOrEmpty(dir) || !Guard.SafePath(dir) || Guard.Personal(dir)) continue;
                if (dir.IndexOf(@"\Package Cache", StringComparison.OrdinalIgnoreCase) >= 0 || dir.IndexOf("InstallShield", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (Paths.AppRoots().Any(r => r.Equals(dir, StringComparison.OrdinalIgnoreCase))) continue;
                return dir;
            }
            return "";
        }

        /// Last launch times that Explorer records for the current user.
        static Dictionary<string, DateTime> Usage()
        {
            var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            const string root = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
            foreach (string g in Reg.Children("HKCU", root))
                using (var k = Reg.Open("HKCU", root + "\\" + g + "\\Count"))
                {
                    if (k == null) continue;
                    foreach (string v in k.GetValueNames())
                    {
                        var data = k.GetValue(v) as byte[];
                        if (data == null || data.Length < 68) continue;
                        long ft = BitConverter.ToInt64(data, 60);
                        if (ft <= 0) continue;
                        string p = new string(v.Select(Rot13).ToArray());
                        p = p.Replace("{6D809377-6AF0-444B-8957-A3773F02200E}", Paths.F(Environment.SpecialFolder.ProgramFiles))
                             .Replace("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Paths.F(Environment.SpecialFolder.ProgramFilesX86));
                        if (p.Length < 4 || p[1] != ':') continue;
                        try { var t = DateTime.FromFileTime(ft); if (!map.ContainsKey(p) || map[p] < t) map[p] = t; } catch (Exception) { }
                    }
                }
            return map;
        }
        static char Rot13(char c)
        {
            if (c >= 'a' && c <= 'z') return (char)('a' + (c - 'a' + 13) % 26);
            if (c >= 'A' && c <= 'Z') return (char)('A' + (c - 'A' + 13) % 26);
            return c;
        }
    }

    public static class Cmd
    {
        public static string IconFile(string spec) { return Regex.Replace((spec ?? "").Trim(), @",\s*-?\d+$", "").Trim().Trim('"'); }

        /// Splits an uninstall command into program and arguments, including unquoted paths with spaces.
        public static Tuple<string, string> Parse(string cmd)
        {
            cmd = Environment.ExpandEnvironmentVariables((cmd ?? "").Trim());
            if (cmd.StartsWith("\""))
            {
                int q = cmd.IndexOf('"', 1);
                if (q > 0) return Tuple.Create(cmd.Substring(1, q - 1), cmd.Substring(q + 1).Trim());
            }
            foreach (Match m in Regex.Matches(cmd, @"\.(exe|bat|cmd|com)(?=\s|$)", RegexOptions.IgnoreCase))
            {
                string f = cmd.Substring(0, m.Index + m.Length);
                if (File.Exists(f) || !f.Contains("\\")) return Tuple.Create(f, cmd.Substring(f.Length).Trim());
            }
            var first = Regex.Match(cmd, @"^(.*?\.(?:exe|bat|cmd|com))(?:\s+(.*))?$", RegexOptions.IgnoreCase);
            if (first.Success) return Tuple.Create(first.Groups[1].Value, first.Groups[2].Value.Trim());
            int sp = cmd.IndexOf(' ');
            return sp < 0 ? Tuple.Create(cmd, "") : Tuple.Create(cmd.Substring(0, sp), cmd.Substring(sp + 1).Trim());
        }

        /// Runs a console tool hidden and returns exit code + output.
        public static Tuple<int, string> Run(string file, string args, int timeoutMs)
        {
            var o = new StringBuilder();
            using (var p = new Process())
            {
                p.StartInfo = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (o) o.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (o) o.AppendLine(e.Data); };
                p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch (Exception) { } return Tuple.Create(-1, "Timed out. " + o); }
                p.WaitForExit();
                lock (o) return Tuple.Create(p.ExitCode, o.ToString());
            }
        }
        public static Tuple<int, string> PowerShell(string script, int timeoutMs)
        {
            string full = "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script;
            return Run(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(full)), timeoutMs);
        }
    }

    public enum Outcome { Removed, StillInstalled, Declined, Failed }

    public static class Uninstaller
    {
        public static bool IsAdmin
        {
            get { using (var i = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(i).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        public static bool CanUninstall(InstalledApp a) { return a.UninstallString.Length > 0 || a.QuietString.Length > 0 || MsiCode(a) != null; }

        static string MsiCode(InstalledApp a)
        {
            if (a.IsMsi && Regex.IsMatch(a.KeyName, @"^\{[0-9A-Fa-f-]{36}\}$")) return a.KeyName;
            var m = Regex.Match(a.UninstallString, @"msiexec(?:\.exe)?""?\s.*?(\{[0-9A-Fa-f-]{36}\})", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        public static Tuple<string, string> Command(InstalledApp a, bool quiet)
        {
            string code = MsiCode(a);
            if (code != null) return Tuple.Create(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), "/X" + code + (quiet ? " /passive /norestart" : ""));
            string s = (quiet && a.QuietString.Length > 0) || a.UninstallString.Length == 0 ? a.QuietString : a.UninstallString;
            return Cmd.Parse(s);
        }

        static readonly HashSet<string> Browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "explorer.exe", "iexplore.exe" };

        /// Runs the program's own uninstaller and waits for it and every helper it spawns.
        /// Many uninstallers copy themselves to Temp and return at once, so waiting on one process is not enough.
        public static Outcome Run(InstalledApp a, bool quiet, CancellationToken stopWaiting, out string detail)
        {
            detail = "";
            var c = Command(a, quiet);
            if (c.Item1.Length == 0) { detail = "No uninstall command is registered. Use Force uninstall."; return Outcome.Failed; }
            Process p;
            try
            {
                var si = new ProcessStartInfo(c.Item1, c.Item2) { UseShellExecute = true };
                string dir = null; try { dir = Path.GetDirectoryName(c.Item1); } catch (Exception) { }
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) si.WorkingDirectory = Environment.SystemDirectory;
                p = Process.Start(si);
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) { detail = "The Windows permission prompt was declined."; return Outcome.Declined; }
                detail = ex.Message + " Use Force uninstall if its uninstaller is missing."; return Outcome.Failed;
            }
            if (p != null)
            {
                var tree = new HashSet<int> { p.Id };
                while (!stopWaiting.IsCancellationRequested)
                {
                    var procs = Native.Processes();
                    bool grew = true;
                    while (grew)
                    {
                        grew = false;
                        foreach (var q in procs)
                            if (tree.Contains(q.Parent) && !tree.Contains(q.Pid) && !Browsers.Contains(q.Name)) { tree.Add(q.Pid); grew = true; }
                    }
                    if (!procs.Any(q => tree.Contains(q.Pid))) break;
                    Thread.Sleep(250);
                }
                p.Dispose();
            }
            for (int i = 0; i < 16; i++)       // registry entry often disappears a moment later
            {
                if (!Reg.Exists(a.Hive, a.KeyPath)) return Outcome.Removed;
                Thread.Sleep(250);
            }
            detail = "The uninstaller closed, but the program is still registered. It may have been cancelled or need a restart.";
            return Outcome.StillInstalled;
        }

        public static string RestorePoint(string name)
        {
            if (!IsAdmin) return "Restore point skipped: needs administrator.";
            string safe = Regex.Replace(name, @"[^\w .-]", "");
            var r = Cmd.PowerShell("Checkpoint-Computer -Description 'Uproot: " + safe + "' -RestorePointType APPLICATION_UNINSTALL -ErrorAction Stop -WarningVariable w; if($w){Write-Output $w; exit 2}", 180000);
            if (r.Item1 == 0) return "";
            return r.Item1 == 2 ? "Windows skipped the restore point (it allows one every 24 hours)." : "Restore point failed. System Protection may be off.";
        }

        public static List<Process> RunningFrom(string dir)
        {
            var l = new List<Process>();
            if (string.IsNullOrEmpty(dir)) return l;
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses())
                if (p.Id != me && Guard.Inside(Native.ExePath(p.Id), dir)) l.Add(p); else p.Dispose();
            return l;
        }
    }

    public static class Native
    {
        public class Proc { public int Pid, Parent; public string Name; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PE32 { public uint dwSize, cntUsage, pid; public IntPtr heap; public uint module, threads, parent; public int pri; public uint flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string exe; }
        [DllImport("kernel32", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint f, uint pid);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PE32 e);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PE32 e);
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32")] static extern IntPtr OpenProcess(uint a, bool i, int pid);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint f, StringBuilder s, ref int n);

        public static List<Proc> Processes()
        {
            var l = new List<Proc>();
            IntPtr h = CreateToolhelp32Snapshot(2, 0);
            if (h == new IntPtr(-1)) return l;
            var e = new PE32(); e.dwSize = (uint)Marshal.SizeOf(typeof(PE32));
            if (Process32FirstW(h, ref e)) do l.Add(new Proc { Pid = (int)e.pid, Parent = (int)e.parent, Name = e.exe }); while (Process32NextW(h, ref e));
            CloseHandle(h);
            return l;
        }
        public static string ExePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return "";
            var s = new StringBuilder(1024); int n = s.Capacity;
            bool ok = QueryFullProcessImageNameW(h, 0, s, ref n); CloseHandle(h);
            return ok ? s.ToString() : "";
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOP { public IntPtr hwnd; public uint func; public string from, to; public ushort flags; public bool aborted; public IntPtr map; public string title; }
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref SHFILEOP op);

        /// Moves to the Recycle Bin. If Windows can't recycle it (too big), Windows itself asks before deleting for good.
        public static bool Recycle(string path)
        {
            var op = new SHFILEOP { func = 3, from = path + "\0\0", flags = 0x40 | 0x10 | 0x4 | 0x4000 | 0x400 };
            int r = SHFileOperationW(ref op);
            return r == 0 && !op.aborted && !File.Exists(path) && !Directory.Exists(path);
        }

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [DllImport("user32")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("shell32", CharSet = CharSet.Unicode)] public static extern uint ExtractIconExW(string f, int i, IntPtr[] large, IntPtr[] small, uint n);
        [DllImport("user32")] public static extern bool DestroyIcon(IntPtr h);
    }

    public static class Disk
    {
        public static long Size(string path)
        {
            try { if (File.Exists(path)) return new FileInfo(path).Length; } catch (Exception) { return 0; }
            long t = 0; var st = new Stack<string>(); st.Push(path);
            while (st.Count > 0)
            {
                try
                {
                    foreach (var e in new DirectoryInfo(st.Pop()).EnumerateFileSystemInfos())
                    {
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        var f = e as FileInfo; if (f != null) t += f.Length; else st.Push(e.FullName);
                    }
                }
                catch (Exception) { }
            }
            return t;
        }
        public static string Text(long b)
        {
            if (b <= 0) return "";
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.0") + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0") + " MB";
            return Math.Max(1, b >> 10) + " KB";
        }
    }
}
