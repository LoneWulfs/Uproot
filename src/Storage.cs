// Storage helper, attached-files view, and app suggestions.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Uproot
{
    public enum Clean { Tip, Cache, OldTemp, RecycleBin, DockerCache, OllamaModel, Dependencies, UserFile }

    public class StorageItem
    {
        public const string Safe = "Safe to clear", Review = "Review first", Tip = "Tip";
        public string Title = "", Detail = "", Group = "", Type = "", Path = "", Process = "";
        public List<string> Folders = new List<string>(); public long Size; public Clean Action;
    }

    public static class Storage
    {
        const int TempDays = 7;
        [StructLayout(LayoutKind.Sequential, Pack = 8)] struct BinInfo { public int cb; public long size, count; }
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBinW(string root, ref BinInfo i);
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBinW(IntPtr h, string root, uint flags);

        public static DriveInfo SystemDrive() { return new DriveInfo(Paths.F(Environment.SpecialFolder.Windows).Substring(0, 1)); }

        /// Folders that programs rebuild or download again by themselves. Only these can be deleted as a cache.
        public static List<StorageItem> KnownCaches()
        {
            string home = Paths.Profile, loc = Paths.F(Environment.SpecialFolder.LocalApplicationData); var l = new List<StorageItem>();
            Action<string, string, string, string> add = (t, d, p, proc) => { if (Directory.Exists(p)) l.Add(new StorageItem { Title = t, Detail = d, Type = "Download cache", Group = StorageItem.Safe, Action = Clean.Cache, Path = p, Folders = new List<string> { p }, Process = proc }); };
            add("npm cache", "Downloaded again when a project needs it", Path.Combine(loc, @"npm-cache\_cacache"), "");
            add("pip cache", "Downloaded again when a project needs it", Path.Combine(loc, @"pip\cache"), "");
            add("uv cache", "Downloaded again when needed. May free less than shown, because projects can share these files", Path.Combine(loc, @"uv\cache"), "uv");
            add("Bun cache", "Downloaded again when needed. May free less than shown, because projects can share these files", Path.Combine(home, @".bun\install\cache"), "bun");
            add("Yarn cache", "Downloaded again when a project needs it", Path.Combine(loc, @"Yarn\Cache"), "");
            add("Gradle cache", "The next Android or Java build will be slower", Path.Combine(home, @".gradle\caches"), "java");
            add("NuGet packages", "Downloaded again on the next .NET build", Path.Combine(home, @".nuget\packages"), "");
            add("Crash reports", "Saved after programs crashed", Path.Combine(loc, "CrashDumps"), "");
            foreach (var b in new[] { new[] { "Chrome", @"Google\Chrome\User Data", "chrome" }, new[] { "Edge", @"Microsoft\Edge\User Data", "msedge" }, new[] { "Brave", @"BraveSoftware\Brave-Browser\User Data", "brave" } })
            {
                var f = Scanner.Dirs(Path.Combine(loc, b[1])).SelectMany(p => new[] { "Cache", "Code Cache", "GPUCache" }.Select(c => Path.Combine(p, c))).Where(Directory.Exists).ToList();
                if (f.Count > 0) l.Add(new StorageItem { Title = b[0] + " browser cache", Detail = "Keeps passwords, bookmarks, history and sign-ins. Close " + b[0] + " first", Type = "Browser cache", Group = StorageItem.Safe, Action = Clean.Cache, Path = Path.Combine(loc, b[1]), Folders = f, Process = b[2] });
            }
            return l;
        }

        public static List<StorageItem> Scan(List<InstalledApp> apps, Action<string> say)
        {
            var l = new List<StorageItem>(); var gate = new object(); Action<StorageItem> add = i => { lock (gate) l.Add(i); };
            string home = Paths.Profile, loc = Paths.F(Environment.SpecialFolder.LocalApplicationData);
            say("Measuring caches and your personal folders. This can take a minute or two…");
            var jobs = new List<Action>();
            foreach (var c in KnownCaches()) { var x = c; jobs.Add(() => { x.Size = x.Folders.Sum(f => Disk.Size(f)); if (x.Size > 20L << 20) add(x); }); }
            jobs.Add(() => { long s = OldTemp(false); if (s > 20L << 20) add(new StorageItem { Title = "Temporary files", Detail = "Untouched for more than " + TempDays + " days. Files in use are skipped", Type = "Temporary", Group = StorageItem.Safe, Action = Clean.OldTemp, Path = Path.GetTempPath(), Size = s }); });
            jobs.Add(() => { var b = new BinInfo(); b.cb = Marshal.SizeOf(typeof(BinInfo)); if (SHQueryRecycleBinW(null, ref b) == 0 && b.size > 1 << 20) add(new StorageItem { Title = "Recycle Bin", Detail = b.count + " items. Emptying it is permanent", Type = "Recycle Bin", Group = StorageItem.Review, Action = Clean.RecycleBin, Size = b.size }); });
            jobs.Add(() => Docker(add)); jobs.Add(() => { foreach (var m in OllamaModels()) add(m); });
            foreach (string root in new[] { Path.Combine(loc, "Docker"), Path.Combine(loc, "wsl") })
                foreach (string f in Shortcuts.Files(root, "*.vhdx", 4)) { long s = Disk.Size(f); if (s > 1L << 30) add(new StorageItem { Title = root.EndsWith("wsl") ? "Linux (WSL) disk" : "Docker disk", Detail = "Don't delete this file. It holds everything inside " + (root.EndsWith("wsl") ? "your Linux system" : "Docker") + ". Clear space inside it, then compact it", Type = "Virtual disk", Group = StorageItem.Tip, Path = f, Size = s }); }
            foreach (var a in apps) if (a.Size >= 1L << 30 && a.LastUsed < DateTime.Now.AddDays(-90)) add(new StorageItem { Title = a.Name, Detail = "Last opened " + a.LastUsed.Value.ToString("d MMM yyyy") + ". Uninstall it from Programs if you no longer need it", Type = "Rarely used program", Group = StorageItem.Tip, Path = a.Location, Size = a.Size });
            var installed = apps.Where(a => a.Location.Length > 0).Select(a => a.Location).ToList();
            Walk(home, true, 0, installed, add, jobs);
            Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, j => { try { j(); } catch (Exception) { } });
            return l.OrderBy(i => i.Group == StorageItem.Safe ? 0 : i.Group == StorageItem.Review ? 1 : 2).ThenByDescending(i => i.Size).ToList();
        }

        // Personal folders only: AppData and program folders are left out. The first two levels become parallel jobs.
        static void Walk(string dir, bool code, int depth, List<string> installed, Action<StorageItem> add, List<Action> jobs)
        {
            FileSystemInfo[] es; try { es = new DirectoryInfo(dir).GetFileSystemInfos(); } catch (Exception) { return; }
            foreach (var e in es)
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0 || ((int)e.Attributes & 0x401000) != 0) continue;    // links and cloud-only files use no space here
                var f = e as FileInfo;
                if (f != null)
                {
                    bool dl = Guard.Inside(f.FullName, Path.Combine(Paths.Profile, "Downloads")), old = f.LastWriteTime < DateTime.Now.AddDays(-90);
                    if (f.Length < (dl && old ? 200L << 20 : 1L << 30)) continue;
                    bool vm = Regex.IsMatch(f.Extension, @"^\.(vhdx?|vdi|vmdk|qcow2)$", RegexOptions.IgnoreCase);
                    add(new StorageItem { Title = f.Name, Detail = f.FullName, Type = vm ? "Virtual disk" : Type(f.Extension), Group = vm ? StorageItem.Tip : StorageItem.Review, Action = vm ? Clean.Tip : Clean.UserFile, Path = f.FullName, Size = f.Length });
                    continue;
                }
                string d = e.FullName;
                if (depth == 0 && (e.Name.Equals("AppData", StringComparison.OrdinalIgnoreCase) || e.Name == ".ollama")) continue;
                if (installed.Any(i => Guard.Inside(d, i))) continue;
                bool own = code && !(depth == 0 && e.Name.StartsWith("."));        // tools keep their own node_modules in dot-folders
                if (e.Name == "node_modules")
                {
                    if (!own || !IsDependencies(d)) continue;
                    var t = File.GetLastWriteTime(Path.Combine(dir, "package.json")); if (t > DateTime.Now.AddDays(-30)) continue;
                    long s = Disk.Size(d);
                    if (s >= 200L << 20) add(new StorageItem { Title = "Packages for " + Path.GetFileName(dir), Detail = d + "  (npm, pnpm or bun install brings it back)", Type = "Project packages", Group = StorageItem.Review, Action = Clean.Dependencies, Path = d, Size = s });
                    continue;
                }
                if (depth < 2) { if (depth == 0) Walk(d, own, 1, installed, add, jobs); else jobs.Add(() => Walk(d, own, 2, installed, add, jobs)); }
                else Walk(d, own, depth + 1, installed, add, jobs);
            }
        }
        static bool IsDependencies(string p) { return Path.GetFileName(p) == "node_modules" && File.Exists(Path.Combine(Path.GetDirectoryName(p), "package.json")); }
        static string Type(string ext)
        {
            ext = ext.ToLowerInvariant();
            if (Regex.IsMatch(ext, @"^\.(mp4|mov|mkv|avi|webm|wmv)$")) return "Video";
            if (Regex.IsMatch(ext, @"^\.(zip|rar|7z|tar|gz|iso|img)$")) return "Archive or disc image";
            if (Regex.IsMatch(ext, @"^\.(gguf|safetensors|ckpt|pt|onnx|partial)$")) return "AI model";
            if (Regex.IsMatch(ext, @"^\.(exe|msi|msix)$")) return "Installer";
            return "Large file";
        }

        static void Docker(Action<StorageItem> add)
        {
            if (Process.GetProcessesByName("com.docker.backend").Length == 0) return;    // never start Docker just to look
            var r = Cmd.Run("docker.exe", "system df --format \"{{.Type}}|{{.Reclaimable}}\"", 60000);
            foreach (string s in r.Item2.Split('\n'))
            {
                var m = Regex.Match(s, @"^Build Cache\|([\d.]+)\s*([kMGT]?)B"); if (!m.Success) continue;
                double n = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture); string u = m.Groups[2].Value;
                long b = (long)(n * (u == "T" ? 1e12 : u == "G" ? 1e9 : u == "M" ? 1e6 : u == "k" ? 1e3 : 1));
                if (b > 50 << 20) add(new StorageItem { Title = "Docker build cache", Detail = "Images, containers and volumes stay. Windows shows the space only after Docker's disk is compacted", Type = "Docker", Group = StorageItem.Safe, Action = Clean.DockerCache, Size = b });
            }
        }

        public static string OllamaName(string rel)
        {
            var p = rel.Split('\\', '/'); if (p.Length < 4) return "";
            string name = string.Join("/", p.Skip(p[0] == "registry.ollama.ai" ? (p[1] == "library" ? 2 : 1) : 0).Take(p.Length)); int cut = name.LastIndexOf('/');
            return name.Substring(0, cut) + ":" + name.Substring(cut + 1);
        }
        static List<StorageItem> OllamaModels()
        {
            var l = new List<StorageItem>(); string root = Path.Combine(Paths.Profile, @".ollama\models\manifests"); if (!Directory.Exists(root)) return l;
            foreach (string f in Shortcuts.Files(root, "*", 6))
                try
                {
                    long s = 0; foreach (Dictionary<string, object> x in (IEnumerable)Json.Read<Dictionary<string, object>>(File.ReadAllText(f))["layers"]) s += Convert.ToInt64(x["size"]);
                    string n = OllamaName(f.Substring(root.Length + 1));
                    if (n.Length > 0 && s > 100L << 20) l.Add(new StorageItem { Title = n, Detail = "Ollama model, added " + File.GetLastWriteTime(f).ToString("d MMM yyyy") + ". Public models can be downloaded again; ones you made yourself can't", Type = "AI model", Group = StorageItem.Review, Action = Clean.OllamaModel, Path = n, Size = s });
                }
                catch (Exception) { }
            return l;
        }

        /// Size of (or, when deleting, bytes removed from) temp files nobody has touched for a week.
        static long OldTemp(bool delete)
        {
            long t = 0; var st = new Stack<string>(); st.Push(Path.GetTempPath()); var limit = DateTime.Now.AddDays(-TempDays);
            while (st.Count > 0)
                try
                {
                    foreach (var e in new DirectoryInfo(st.Pop()).EnumerateFileSystemInfos())
                    {
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        var f = e as FileInfo; if (f == null) { st.Push(e.FullName); continue; }
                        if (f.LastWriteTime > limit || f.CreationTime > limit) continue;
                        long n = f.Length; if (delete) try { f.Delete(); } catch (Exception) { continue; }
                        t += n;
                    }
                }
                catch (Exception) { }
            return t;
        }

        /// Returns "" on success or the reason it was skipped. Each kind re-checks its own target before deleting.
        public static string Run(StorageItem i)
        {
            try
            {
                switch (i.Action)
                {
                    case Clean.Cache:
                        var known = KnownCaches().FirstOrDefault(k => k.Title == i.Title && k.Path == i.Path);
                        if (known == null) return "Not a known cache";
                        if (known.Process.Length > 0 && Process.GetProcessesByName(known.Process).Length > 0) return "Close " + known.Process + " first";
                        string bad = ""; foreach (string f in known.Folders) { string r = DeleteTree(f); if (r.Length > 0) bad = r; } return bad;
                    case Clean.Dependencies: return IsDependencies(i.Path) && Guard.SafePath(i.Path) ? DeleteTree(i.Path) : "Not a project package folder";
                    case Clean.OldTemp: OldTemp(true); return "";
                    case Clean.RecycleBin: return SHEmptyRecycleBinW(IntPtr.Zero, null, 7) == 0 ? "" : "Windows could not empty it";
                    case Clean.DockerCache: return Cmd.Run("docker.exe", "builder prune --force", 600000).Item1 == 0 ? "" : "Docker could not clear it";
                    case Clean.OllamaModel:
                        if (!Regex.IsMatch(i.Path, @"^[\w./:-]+$") || i.Path.StartsWith("-")) return "Unexpected model name";
                        var o = Cmd.Run("ollama.exe", "rm \"" + i.Path + "\"", 60000); return o.Item1 == 0 ? "" : "Ollama could not remove it. Is Ollama running?";
                    case Clean.UserFile: return !Guard.SafePath(i.Path) ? "Protected location" : !File.Exists(i.Path) ? "Not found" : Native.Recycle(i.Path) ? "" : "In use, or not allowed";
                }
                return "Nothing to clear";
            }
            catch (System.ComponentModel.Win32Exception) { return "The program that manages this wasn't found"; }
            catch (Exception ex) { return ex.Message; }
        }

        // rd removes links themselves without following them, and copes with very long paths.
        static string DeleteTree(string p)
        {
            if (!Directory.Exists(p)) return "";
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0 || !Path.IsPathRooted(p) || p.IndexOfAny(new[] { '%', '"', '!' }) >= 0) return "Unsupported folder path";
            Cmd.Run("cmd.exe", "/d /c rd /s /q \"\\\\?\\" + p + "\"", 900000);
            return Directory.Exists(p) ? "Partly cleared. Some files are in use" : "";
        }
    }

    /// Everything connected to one program, for viewing only.
    public static class Attached
    {
        public static List<Leftover> List(InstalledApp a, List<InstalledApp> all)
        {
            var l = Scanner.Scan(a, all);
            if (a.Location.Length > 0 && Directory.Exists(a.Location) && !l.Any(x => x.Kind == Kind.Folder && Guard.Inside(a.Location, x.Path)))
                l.Insert(0, new Leftover { Kind = Kind.Folder, Path = a.Location, Size = Disk.Size(a.Location), Why = "Install folder, shared with other programs" });
            foreach (var x in l) if (x.Kind == Kind.RegistryKey && x.Path == a.KeyPath) x.Why = "Entry in the installed programs list";
            var files = new List<Leftover>();
            foreach (var d in l.Where(x => x.Kind == Kind.Folder).ToList())
            {
                var st = new Stack<string>(); st.Push(d.Path); string name = Path.GetFileName(d.Path);
                while (st.Count > 0)
                    try { foreach (var e in new DirectoryInfo(st.Pop()).EnumerateFileSystemInfos()) { if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue; var f = e as FileInfo; if (f == null) st.Push(e.FullName); else files.Add(new Leftover { Kind = Kind.File, Path = f.FullName, Size = f.Length, Why = "Inside " + name }); } }
                    catch (Exception) { }
            }
            Total = files.Count; l.AddRange(files.OrderByDescending(f => f.Size).Take(MaxFiles)); return l;
        }
        public const int MaxFiles = 500; public static int Total;
    }

    public class Suggestion { public string Name = "", Id = "", Category = "", Why = ""; public bool ForYou; }
    public static class Catalog
    {
        static Suggestion S(string n, string id, string c, string w) { return new Suggestion { Name = n, Id = id, Category = c, Why = w }; }
        public static List<Suggestion> All()
        {
            return new List<Suggestion> {
                S("Bitwarden", "Bitwarden.Bitwarden", "Security", "Password manager that syncs across devices"),
                S("KeePassXC", "KeePassXCTeam.KeePassXC", "Security", "Password manager that keeps everything on this PC"),
                S("Duplicati", "Duplicati.Duplicati", "Backup", "Scheduled, encrypted backups to a drive or the cloud"),
                S("Czkawka", "qarmin.czkawka.gui", "Storage", "Finds duplicate files and similar photos"),
                S("WinDirStat", "WinDirStat.WinDirStat", "Storage", "Shows what fills your drive as a map"),
                S("CrystalDiskInfo", "CrystalDewWorld.CrystalDiskInfo", "Storage", "Checks the health of your drive"),
                S("HandBrake", "HandBrake.HandBrake", "Media", "Shrinks large videos with little visible loss"),
                S("VLC", "VideoLAN.VLC", "Media", "Plays almost any video or audio file"),
                S("OBS Studio", "OBSProject.OBSStudio", "Media", "Screen recording and streaming"),
                S("Audacity", "Audacity.Audacity", "Media", "Audio recording and editing"),
                S("GIMP", "GIMP.GIMP.3", "Media", "Photo and image editing"),
                S("Inkscape", "Inkscape.Inkscape", "Media", "Logos and vector drawing"),
                S("7-Zip", "7zip.7zip", "Everyday", "Opens and creates zip, rar and 7z archives"),
                S("Everything", "voidtools.Everything", "Everyday", "Finds any file by name instantly"),
                S("PowerToys", "Microsoft.PowerToys", "Everyday", "Microsoft's extras: window layouts, bulk rename, colour picker"),
                S("ShareX", "ShareX.ShareX", "Everyday", "Screenshots and short recordings"),
                S("LocalSend", "LocalSend.LocalSend", "Everyday", "Sends files between your phone and PC over Wi-Fi"),
                S("LibreOffice", "TheDocumentFoundation.LibreOffice", "Everyday", "Free documents, spreadsheets and slides"),
                S("SumatraPDF", "SumatraPDF.SumatraPDF", "Everyday", "Small, fast PDF reader"),
                S("Notepad++", "Notepad++.Notepad++", "Everyday", "Text editor with tabs and search"),
                S("Firefox", "Mozilla.Firefox", "Everyday", "Independent web browser"),
                S("pnpm", "pnpm.pnpm", "Developer", "Shares packages between Node projects, so node_modules takes less space"),
                S("Windows Terminal", "Microsoft.WindowsTerminal", "Developer", "Tabbed terminal for PowerShell, cmd and Linux")
            };
        }
        /// Leaves out what is installed and marks the ones that fit this PC, with the reason.
        public static List<Suggestion> Pick(List<Suggestion> all, List<InstalledApp> apps, HashSet<string> ids, double freeShare)
        {
            var names = apps.Select(a => Names.Product(a.Name)).ToList(); Func<string, bool> has = n => names.Any(x => x.Contains(Names.Squash(n)));
            var l = all.Where(s => !ids.Contains(s.Id) && !has(s.Name)).ToList();
            Action<string, bool, string> hint = (id, when, why) => { var s = l.FirstOrDefault(x => x.Id == id); if (s != null && when) { s.ForYou = true; s.Why += ". " + why; } };
            bool pass = has("Bitwarden") || has("KeePass") || has("1Password") || has("Dashlane") || has("NordPass") || has("Proton Pass");
            hint("Bitwarden.Bitwarden", !pass, "No password manager found among your programs");
            hint("Duplicati.Duplicati", !(has("Backup") || has("Macrium") || has("Acronis") || has("Veeam") || has("Duplicati")), "No backup program found");
            hint("qarmin.czkawka.gui", freeShare < 0.2, "Your drive is getting full");
            hint("HandBrake.HandBrake", has("VideoPad") || has("OBS") || has("DaVinci") || has("Premiere"), "You edit or record video");
            hint("pnpm.pnpm", has("Node.js") && !File.Exists(Path.Combine(Paths.F(Environment.SpecialFolder.ApplicationData), @"npm\pnpm.cmd")), "You use Node.js");
            hint("Microsoft.PowerToys", true, "Useful on almost any PC"); hint("voidtools.Everything", true, "Useful on almost any PC");
            hint("7zip.7zip", !has("WinRAR"), "No archive program found"); hint("VideoLAN.VLC", true, "No VLC found");
            return l.OrderByDescending(s => s.ForYou).ThenBy(s => s.Category).ThenBy(s => s.Name).ToList();
        }
        public static List<Suggestion> Load()
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (var u in Updates.Parse(Cmd.Run("winget.exe", "list --source winget --disable-interactivity", 60000).Item2)) ids.Add(u.Id); }
            catch (Exception) { throw new Exception("winget (App Installer) isn't available on this PC."); }
            var d = Storage.SystemDrive(); return Pick(All(), Inventory.Load(), ids, d.AvailableFreeSpace / (double)d.TotalSize);
        }
        public static List<Suggestion> Search(string q)
        {
            q = Regex.Replace(q, @"[^\w .+]", " ").Trim(); if (q.Length < 2) return new List<Suggestion>();
            return Updates.Parse(Cmd.Run("winget.exe", "search --query \"" + q + "\" --source winget --count 40 --disable-interactivity", 60000).Item2)
                .Where(u => !u.Id.Contains("…")).Select(u => S(u.Name, u.Id, "Search result", u.Id + "  " + u.Current + ". From the public winget catalogue; check the publisher")).ToList();
        }
        public static string Install(Suggestion s)
        {
            if (!Regex.IsMatch(s.Id, @"^\w[\w.+-]*$")) return "Unexpected package ID";
            var r = Cmd.Run("winget.exe", "install --id " + s.Id + " --exact --source winget --silent --disable-interactivity --accept-package-agreements --accept-source-agreements", 1800000);
            return r.Item1 == 0 ? "" : "winget could not install it (code 0x" + r.Item1.ToString("X8") + ")";
        }
    }
}
