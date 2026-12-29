// What is running, how much memory it holds, whether it looks legitimate, and closing it safely.
// Scanning changes nothing. Only Close and End stop programs, and both re-check every process first.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Uproot
{
    public enum Trust { Suspicious, Unverified, Verified, Windows }

    public class Signature { public string Status = "", Org = "", Company = "", Description = ""; public bool Valid { get { return Status == "Valid"; } } }

    public class Proc
    {
        public int Pid, Parent, Session; public long Started, Ram, Total; public string Name = "", Path = "", Args = "";
    }

    /// One line on the Memory page: every process of the same program.
    public class Running
    {
        public string Name = "", Exe = "", Path = "", Script = "", Publisher = "", Hint = "", Keep = "";     // Keep = why it can't be closed here
        public List<Proc> Procs = new List<Proc>(); public Trust Trust; public List<string> Why = new List<string>();
        public bool Window, Startup, Suggested;
        public long Ram { get { return Procs.Sum(p => p.Ram); } }
        public long Total { get { return Procs.Sum(p => Math.Max(p.Total, p.Ram)); } }
        public bool CanClose { get { return Keep.Length == 0; } }
    }

    public class MemoryState { public long Ram, RamFree, Limit, LimitFree; }

    public static class Memory
    {
        // ---------- Windows calls ----------
        [StructLayout(LayoutKind.Sequential)] struct MEMSTATUS { public uint len, load; public ulong phys, physFree, page, pageFree, virt, virtFree, ext; }
        [StructLayout(LayoutKind.Sequential)] struct USTR { public ushort len, max; public IntPtr buf; }
        [StructLayout(LayoutKind.Sequential)] struct PIDNAME { public IntPtr pid; public USTR name; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MEMSTATUS m);
        [DllImport("ntdll")] static extern int NtQuerySystemInformation(int c, IntPtr b, int n, out int need);
        [DllImport("ntdll")] static extern int NtQuerySystemInformation(int c, ref PIDNAME b, int n, out int need);
        [DllImport("ntdll")] static extern int NtQueryInformationProcess(IntPtr h, int c, IntPtr b, int n, out int need);
        [DllImport("kernel32")] static extern IntPtr OpenProcess(uint a, bool i, int pid);
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int QueryDosDeviceW(string d, StringBuilder s, int n);
        [DllImport("user32")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32")] static extern int GetWindowTextLengthW(IntPtr h);
        [DllImport("user32")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);

        public static MemoryState State()
        {
            var m = new MEMSTATUS(); m.len = (uint)Marshal.SizeOf(typeof(MEMSTATUS)); GlobalMemoryStatusEx(ref m);
            return new MemoryState { Ram = (long)m.phys, RamFree = (long)m.physFree, Limit = (long)m.page, LimitFree = (long)m.pageFree };
        }

        /// Reads every process in one call. Unlike Process.GetProcesses this includes private RAM, and works without administrator.
        public static List<Proc> Snapshot()
        {
            int size = 1 << 20, need; IntPtr b = Marshal.AllocHGlobal(size); var l = new List<Proc>();
            try
            {
                int r; while ((r = NtQuerySystemInformation(5, b, size, out need)) == unchecked((int)0xC0000004)) { Marshal.FreeHGlobal(b); b = IntPtr.Zero; size = Math.Max(size * 2, need + 65536); b = Marshal.AllocHGlobal(size); }
                if (r != 0) return l;
                for (IntPtr e = b; ; )
                {
                    int next = Marshal.ReadInt32(e), len = (ushort)Marshal.ReadInt16(e, 56); IntPtr s = Marshal.ReadIntPtr(e, 64); int pid = (int)Marshal.ReadInt64(e, 80);
                    if (pid != 0) l.Add(new Proc { Pid = pid, Parent = (int)Marshal.ReadInt64(e, 88), Session = Marshal.ReadInt32(e, 100), Started = Marshal.ReadInt64(e, 32), Ram = Marshal.ReadInt64(e, 8), Total = Marshal.ReadInt64(e, 200), Name = s == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(s, len / 2) });
                    if (next == 0) break; e = IntPtr.Add(e, next);
                }
            }
            finally { if (b != IntPtr.Zero) Marshal.FreeHGlobal(b); }
            return l;
        }

        static Dictionary<string, string> Devices()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string v in Environment.GetLogicalDrives()) { var s = new StringBuilder(512); if (QueryDosDeviceW(v.Substring(0, 2), s, 512) > 0) d[s.ToString()] = v.Substring(0, 2); }
            return d;
        }
        static string PathOf(int pid, Dictionary<string, string> dev)
        {
            var q = new PIDNAME { pid = new IntPtr(pid) }; q.name.max = 2048; q.name.buf = Marshal.AllocHGlobal(2048);
            try
            {
                int n; if (NtQuerySystemInformation(88, ref q, Marshal.SizeOf(typeof(PIDNAME)), out n) == 0 && q.name.len > 0)
                {
                    string s = Marshal.PtrToStringUni(q.name.buf, q.name.len / 2);
                    foreach (var d in dev) if (s.StartsWith(d.Key + "\\", StringComparison.OrdinalIgnoreCase)) return d.Value + s.Substring(d.Key.Length);
                }
            }
            finally { Marshal.FreeHGlobal(q.name.buf); }
            return Native.ExePath(pid);
        }
        static string ArgsOf(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return ""; IntPtr b = IntPtr.Zero;
            try
            {
                int n; NtQueryInformationProcess(h, 60, IntPtr.Zero, 0, out n); if (n <= 0 || n > 1 << 20) return "";
                b = Marshal.AllocHGlobal(n); if (NtQueryInformationProcess(h, 60, b, n, out n) != 0) return "";
                var u = (USTR)Marshal.PtrToStructure(b, typeof(USTR)); return u.len == 0 ? "" : Marshal.PtrToStringUni(u.buf, u.len / 2);
            }
            finally { if (b != IntPtr.Zero) Marshal.FreeHGlobal(b); CloseHandle(h); }
        }
        static List<Tuple<int, IntPtr>> Windows()
        {
            var l = new List<Tuple<int, IntPtr>>();
            // Windows on other virtual desktops count too: they can hold unsaved work.
            EnumWindows((h, x) => { if (IsWindowVisible(h) && GetWindowTextLengthW(h) > 0) { int pid; Native.GetWindowThreadProcessId(h, out pid); l.Add(Tuple.Create(pid, h)); } return true; }, IntPtr.Zero);
            return l;
        }

        // ---------- who made it ----------
        static readonly ConcurrentDictionary<string, Signature> Known = new ConcurrentDictionary<string, Signature>(StringComparer.OrdinalIgnoreCase);
        static string Stamp(string p) { try { var f = new FileInfo(p); return p + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks; } catch (Exception) { return p; } }
        static Signature SigOf(string p) { Signature s; return Known.TryGetValue(Stamp(p), out s) ? s : new Signature(); }
        /// Windows' own signature check, which also covers system files signed through a catalog. Results are kept until the file changes.
        static void CheckSignatures(IEnumerable<string> paths)
        {
            var todo = paths.Where(p => p.Length > 0 && !Known.ContainsKey(Stamp(p)) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int parts = todo.Count > 30 ? 3 : 1; System.Threading.Tasks.Parallel.For(0, parts, k => CheckPart(todo.Where((p, i) => i % parts == k).ToList()));
        }
        static void CheckPart(List<string> todo)
        {
            if (todo.Count == 0) return;
            string list = Paths.Data("check-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                File.WriteAllLines(list, todo, new UTF8Encoding(false));
                var r = Cmd.PowerShell("$i=0;foreach($f in [IO.File]::ReadAllLines('" + list.Replace("'", "''") + "')){$s=Get-AuthenticodeSignature -LiteralPath $f -ErrorAction SilentlyContinue;'{0}|{1}|{2}' -f $i,$s.Status,$s.SignerCertificate.Subject;$i++}", 90000);
                foreach (string line in r.Item2.Split('\n'))
                {
                    var c = line.Trim().Split(new[] { '|' }, 3); int i; if (c.Length < 3 || !int.TryParse(c[0], out i) || i >= todo.Count) continue;
                    var s = new Signature { Status = c[1], Org = OrgOf(c[2]) };
                    try { var v = FileVersionInfo.GetVersionInfo(todo[i]); s.Company = (v.CompanyName ?? "").Trim(); s.Description = (v.FileDescription ?? "").Trim(); } catch (Exception) { }
                    Known[Stamp(todo[i])] = s;
                }
            }
            finally { try { File.Delete(list); } catch (Exception) { } }
        }
        public static string OrgOf(string subject)
        {
            var m = Regex.Match(subject, @"(?:^|,\s*)O=(?:""([^""]+)""|([^,]+))"); if (!m.Success) m = Regex.Match(subject, @"(?:^|,\s*)CN=(?:""([^""]+)""|([^,]+))");
            return m.Success ? (m.Groups[1].Value + m.Groups[2].Value).Trim() : "";
        }

        // ---------- does it look legitimate ----------
        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase); }
        static readonly HashSet<string> Core = Set("svchost lsass csrss winlogon services smss wininit explorer dwm taskhostw runtimebroker conhost sihost ctfmon spoolsv fontdrvhost rundll32 dllhost regsvr32 taskmgr searchindexer audiodg wudfhost dashost userinit logonui");
        static readonly HashSet<string> Hosts = Set("powershell pwsh cmd wscript cscript mshta python pythonw node java javaw ruby perl bun deno bash");
        static readonly HashSet<string> WindowsTools = Set("powershell cmd wscript cscript mshta notepad mspaint");     // in the Windows folder, but started by people and apps
        static string Win { get { return Paths.F(Environment.SpecialFolder.Windows); } }
        static string Base(string exe) { return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe.Substring(0, exe.Length - 4) : exe; }

        public static Trust Judge(string exe, string path, string args, Signature s, bool startup, bool window, List<string> why)
        {
            string n = Base(exe);
            if (path.Length == 0)
            {
                if (n == exe) { why.Add("Built into Windows. It has no program file of its own."); return Trust.Windows; }
                why.Add("Windows wouldn't say where this runs from, so it couldn't be checked. Restarting Uproot as administrator may help."); return Trust.Unverified;
            }
            bool inWin = Guard.Inside(path, Win), store = Guard.Inside(path, Path.Combine(Paths.F(Environment.SpecialFolder.ProgramFiles), "WindowsApps"));
            bool danger = false;
            if (Core.Contains(n) && !inWin) { why.Add("Uses the name of a Windows program (" + n + ") but doesn't run from the Windows folder. Malware often does this."); danger = true; }
            else if (!s.Valid && !Core.Contains(n)) { string like = Core.FirstOrDefault(c => c.Length >= 6 && OneApart(c, n.ToLowerInvariant())); if (like != null) { why.Add("Its name is one character away from the Windows program " + like + ", and it isn't signed."); danger = true; } }
            if (s.Status == "HashMismatch") { why.Add("The file was changed after its publisher signed it. That can mean damage or tampering."); danger = true; }
            if (Regex.IsMatch(exe, @"\.(pdf|docx?|xlsx?|jpe?g|png|txt|mp4|zip)\.exe$", RegexOptions.IgnoreCase)) { why.Add("Its name pretends to be a document."); danger = true; }
            if ((n.Equals("mshta", StringComparison.OrdinalIgnoreCase) || n.Equals("wscript", StringComparison.OrdinalIgnoreCase) || n.Equals("cscript", StringComparison.OrdinalIgnoreCase)) && Regex.IsMatch(args, @"https?://", RegexOptions.IgnoreCase)) { why.Add("A Windows script tool is running something straight from the internet."); danger = true; }
            if (danger) return Trust.Suspicious;

            bool host = Hosts.Contains(n);
            if (s.Valid)
            {
                bool ms = s.Org.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);
                why.Add(inWin && ms ? "Part of Windows, signed by Microsoft." : "Signed by " + s.Org + ". A signature shows who made it, not that it is harmless.");
                if (!host) return inWin && ms ? Trust.Windows : Trust.Verified;
                why.Add("It runs scripts, and the signature doesn't cover the script itself.");
                if (Regex.IsMatch(args, @"\s-e(nc|ncodedcommand)?\s+[A-Za-z0-9+/=]{40,}", RegexOptions.IgnoreCase)) why.Add("Its command is encoded, so it can't be read at a glance. Some normal tools do this too.");
                return Trust.Unverified;
            }
            if (store) { why.Add("Installed as a Windows app package, in a folder only Windows can change."); return Trust.Verified; }
            if (s.Status.Length == 0) { why.Add("Its signature couldn't be read."); return Trust.Unverified; }

            why.Add(s.Status == "NotSigned" ? "It isn't signed, so its maker can't be confirmed. Many small and open-source programs aren't." : "It has a signature, but Windows doesn't trust it.");
            int points = 0; string p = Paths.Profile;
            if (new[] { Path.GetTempPath(), Path.Combine(Win, "Temp"), Path.Combine(Path.GetDirectoryName(p), "Public"), Path.GetPathRoot(path) + "$Recycle.Bin" }.Any(t => Guard.Inside(path, t))) { points += 2; why.Add("It runs from a temporary or shared folder, where installed programs don't normally live."); }
            if (Guard.Inside(path, Path.Combine(p, "Downloads"))) why.Add("It runs from your Downloads folder.");
            if (startup) { points++; why.Add("It starts with Windows."); }
            if (s.Company.Length == 0) { points++; why.Add("The file doesn't name a company."); }
            if (!window && Guard.Inside(path, p)) { points++; why.Add("It runs from your user folder without showing a window."); }
            return points >= 3 ? Trust.Suspicious : Trust.Unverified;
        }
        /// True when one letter was changed, added, dropped or swapped with its neighbour.
        public static bool OneApart(string a, string b)
        {
            if (a == b || Math.Abs(a.Length - b.Length) > 1) return false;
            int i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
            string x = a.Substring(i), y = b.Substring(i);
            if (x.Length == y.Length) return x.Substring(1) == y.Substring(1) || x.Length > 1 && x[0] == y[1] && x[1] == y[0] && x.Substring(2) == y.Substring(2);
            return x.Length > y.Length ? x.Substring(1) == y : y.Substring(1) == x;
        }

        // ---------- advice ----------
        /// Names, what to tell the user, and whether Tick suggestions picks it when it has no window open.
        static readonly Tuple<HashSet<string>, string, bool>[] Hints = {
            Tuple.Create(Set("llama-server ollama_llama_server"), "An AI model kept loaded by Ollama or a similar app. Closing it stops any answer in progress. The model loads again when needed.", true),
            Tuple.Create(Set("chrome msedge brave firefox opera vivaldi"), "Closing unused tabs also frees memory.", true),
            Tuple.Create(Set("steam steamwebhelper epicgameslauncher epicwebhelper riotclientservices eadesktop battle.net galaxyclient"), "Game launcher. Closing it stops downloads and closes its games' online features.", true),
            Tuple.Create(Set("discord slack ms-teams teams telegram whatsapp whatsapp.root"), "You won't get messages or calls while it's closed.", false),
            Tuple.Create(Set("spotify copilot copilotapp m365copilot"), "Waits in the background so it opens faster.", true),
            Tuple.Create(Set("onedrive dropbox googledrivefs"), "Closing it pauses file syncing.", false) };
        /// Closing these by force can lose data or break what depends on them.
        static readonly Tuple<HashSet<string>, string>[] Keeps = {
            Tuple.Create(Set("vmmem vmmemwsl"), "Memory used by Linux (WSL) and Docker. To free it, quit Docker Desktop, then run wsl --shutdown in a terminal."),
            Tuple.Create(new HashSet<string>(new[] { "Docker Desktop", "com.docker.backend", "com.docker.build", "docker", "docker-sandbox" }, StringComparer.OrdinalIgnoreCase), "Quit it from the Docker icon near the clock, so containers stop safely."),
            Tuple.Create(Set("virtualboxvm vboxheadless vmware-vmx qemu-system-x86_64"), "A virtual machine. Shut it down from inside, so its data stays safe."),
            Tuple.Create(Set("postgres mysqld mariadbd mongod sqlservr redis-server"), "A database. Stop it with its own tools, so its data stays safe."),
            Tuple.Create(new HashSet<string>(new[] { "Memory Compression" }, StringComparer.OrdinalIgnoreCase), "Windows squeezes idle memory in here. It shrinks when you close other programs.") };

        static HashSet<string> StartupPrograms()
        {
            var h = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string hive in new[] { "HKCU", "HKLM" }) foreach (string k in new[] { @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
                    try { using (var r = Reg.Open(hive, k)) if (r != null) foreach (string v in r.GetValueNames()) h.Add(Guard.Norm(Cmd.Parse(Convert.ToString(r.GetValue(v))).Item1)); } catch (Exception) { }
            return h;
        }
        /// The script a host such as python or node is running. Other arguments are left out, because they can hold passwords.
        public static string ScriptOf(string args)
        {
            var m = Regex.Match(args, @"""([^""]+\.(?:py|pyw|js|mjs|cjs|ts|ps1|vbs|bat|cmd|jar|rb|hta))""|(?<=\s)([^\s""]+\.(?:py|pyw|js|mjs|cjs|ts|ps1|vbs|bat|cmd|jar|rb|hta))(?=\s|$)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value + m.Groups[2].Value;
            m = Regex.Match(args, @"\s-m\s+([\w.]+)"); return m.Success ? m.Groups[1].Value : "";
        }

        public static List<Running> Scan()
        {
            var all = Snapshot(); var dev = Devices(); foreach (var p in all) if (p.Name.Contains(".") || p.Name.Contains(" ") == false) p.Path = p.Pid == 4 ? "" : PathOf(p.Pid, dev);
            foreach (var p in all) if (!p.Path.Contains("\\")) p.Path = "";
            var me = Process.GetCurrentProcess(); int self = me.Id, session = me.SessionId; var by = all.ToDictionary(p => p.Pid);
            CheckSignatures(all.Select(p => p.Path)); var starts = StartupPrograms(); var win = Windows(); var groups = new Dictionary<string, Running>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in all)
            {
                var owner = p; Proc up;       // an app's embedded browser counts towards that app
                for (int i = 0; i < 6 && owner.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase) && by.TryGetValue(owner.Parent, out up) && up.Started <= owner.Started; i++) owner = up;
                if (Guard.Inside(owner.Path, Win) || owner.Path.Length == 0) owner = p;
                string n = Base(owner.Name), script = ""; if (Hosts.Contains(n)) { owner.Args = ArgsOf(owner.Pid); script = ScriptOf(owner.Args); }
                string key = (script.Length > 0 ? n + "|" + script : owner.Path.Length > 0 ? owner.Path : owner.Name) + "|" + (owner.Session == session);
                Running g; if (!groups.TryGetValue(key, out g)) groups[key] = g = new Running { Exe = owner.Name, Path = owner.Path, Script = script };
                g.Procs.Add(p); if (owner != p && !g.Procs.Contains(owner)) p.Args = owner.Args;
            }
            foreach (var g in groups.Values) Describe(g, starts, win, self, session);
            return groups.Values.OrderBy(g => g.Trust == Trust.Suspicious ? 0 : 1).ThenByDescending(g => g.Total).ToList();
        }

        static void Describe(Running g, HashSet<string> starts, List<Tuple<int, IntPtr>> win, int self, int session)
        {
            string n = Base(g.Exe); var pids = new HashSet<int>(g.Procs.Select(p => p.Pid));
            g.Window = win.Any(w => pids.Contains(w.Item1)); g.Startup = starts.Contains(Guard.Norm(g.Path));
            // The same script can run through two copies of its host, so the least trusted copy decides.
            var own = g.Procs.Where(p => p.Name.Equals(g.Exe, StringComparison.OrdinalIgnoreCase)).ToList(); if (own.Count == 0) own = g.Procs;
            g.Trust = Trust.Windows; bool first = true;
            foreach (var x in own.GroupBy(p => p.Path + "|" + p.Args).Select(q => q.First()))
            {
                var why = new List<string>(); var t = Judge(g.Exe, x.Path, x.Args, SigOf(x.Path), g.Startup, g.Window, why);
                if (first || t < g.Trust) { g.Trust = t; g.Why = why; g.Path = x.Path; first = false; }
            }
            var s = SigOf(g.Path); g.Publisher = s.Valid ? s.Org : "";
            // An unverified file can claim any name, so it is shown under its file name.
            g.Name = (g.Trust >= Trust.Verified || s.Valid) && s.Description.Length > 0 && s.Description.Length < 60 ? s.Description : n;
            if (g.Script.Length > 0) g.Name = n + ": " + (g.Script.Contains("\\") || g.Script.Contains("/") ? Regex.Match(g.Script, @"[^\\/]+$").Value : g.Script);

            var keep = Keeps.FirstOrDefault(k => k.Item1.Contains(n)); var hint = Hints.FirstOrDefault(k => k.Item1.Contains(n));
            if (hint != null) g.Hint = hint.Item2;
            if (pids.Contains(self)) g.Keep = "This is Uproot itself.";
            else if (keep != null) g.Keep = keep.Item2;
            else if (g.Path.Length == 0) g.Keep = g.Trust == Trust.Windows ? "Part of Windows. It needs to keep running." : "Uproot can't identify it, so it won't close it.";
            else if (Guard.Inside(g.Path, Win) && !WindowsTools.Contains(n)) g.Keep = "Part of Windows. It needs to keep running.";
            else if (g.Procs.Any(p => p.Session != session)) g.Keep = "A background service. Windows would restart it, so uninstall its program if you don't need it.";
            if (g.Trust == Trust.Suspicious) g.Hint = "Look at Details, then use Scan file before doing anything else.";
            else if (g.CanClose && g.Hint.Length == 0) g.Hint = g.Window ? "Open now. Save your work before closing it." : g.Trust == Trust.Unverified ? "Close it only if you know what it does." : "Running in the background. You can close it if you aren't using it.";
            g.Suggested = g.CanClose && !g.Window && hint != null && hint.Item3 && g.Trust == Trust.Verified && g.Total >= 150L << 20;
        }

        // ---------- closing ----------
        /// The processes of this program that are still the ones that were listed. Windows reuses process numbers, so number, start time and file must all match.
        public static List<Proc> Alive(Running g)
        {
            var now = Snapshot().ToDictionary(p => p.Pid); var dev = Devices(); Proc q;
            return g.Procs.Where(p => now.TryGetValue(p.Pid, out q) && q.Started == p.Started && PathOf(p.Pid, dev).Equals(p.Path, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        /// Asks windows to close, as the X button does, so programs can offer to save. Returns true once nothing is left.
        public static bool Close(Running g, int waitMs)
        {
            if (!g.CanClose) return false;
            var pids = new HashSet<int>(Alive(g).Select(p => p.Pid)); foreach (var w in Windows().Where(w => pids.Contains(w.Item1))) PostMessageW(w.Item2, 0x10, IntPtr.Zero, IntPtr.Zero);
            for (int t = 0; ; t += 250) { if (Alive(g).Count == 0) return true; if (t >= waitMs) return false; Thread.Sleep(250); }
        }
        /// Ends it at once. Unsaved work is lost. Returns "" or what went wrong.
        public static string End(Running g)
        {
            if (!g.CanClose) return g.Keep;
            string bad = "";
            foreach (var p in Alive(g))
                try { using (var x = Process.GetProcessById(p.Pid)) { x.Kill(); x.WaitForExit(3000); } }
                catch (ArgumentException) { } catch (InvalidOperationException) { }
                catch (Exception ex) { bad = ex.Message + (Uninstaller.IsAdmin ? "" : ". It may need administrator."); }
            return Alive(g).Count == 0 ? "" : bad.Length > 0 ? bad : "It is still running.";
        }

        /// Scans one file with Microsoft Defender. Nothing is removed. Item1: true = clean, false = threat found, null = couldn't scan.
        public static Tuple<bool?, string> Defender(string path)
        {
            string exe = Path.Combine(Paths.F(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
            if (path.Length == 0 || !File.Exists(path)) return Tuple.Create((bool?)null, "There is no file to scan."); if (!File.Exists(exe)) return Tuple.Create((bool?)null, "Microsoft Defender wasn't found.");
            var r = Cmd.Run(exe, "-Scan -ScanType 3 -File \"" + path + "\" -DisableRemediation", 180000);
            if (r.Item1 == 0 && r.Item2.IndexOf("found no threats", StringComparison.OrdinalIgnoreCase) >= 0) return Tuple.Create((bool?)true, "Microsoft Defender found no threats in this file.");
            var m = Regex.Match(r.Item2, @"found (\d+) threats?", RegexOptions.IgnoreCase); if (m.Success && m.Groups[1].Value != "0") return Tuple.Create((bool?)false, "Microsoft Defender found a threat in this file. Open Windows Security to remove it.");
            return Tuple.Create((bool?)null, "Microsoft Defender couldn't scan it. Another antivirus may be in charge, or Defender may be off.");
        }
    }
}
