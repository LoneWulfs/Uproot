// Store apps, browser extensions, updates, health check, permissions, shredder.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Uproot
{
    public class StoreApp { public string Name = "", FullName = "", Publisher = "", Version = "", Folder = ""; }
    public static class StoreApps
    {
        public static List<StoreApp> Load()
        {
            var r = Cmd.PowerShell(
                "$n=@{}; Get-StartApps | ForEach-Object { $f=($_.AppID -split '!')[0]; if(-not $n[$f]){$n[$f]=$_.Name} };" +
                "$l=@(Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and \"$($_.SignatureKind)\" -ne 'System' -and -not $_.IsResourcePackage } | ForEach-Object {" +
                "$d=$n[$_.PackageFamilyName]; if(-not $d){$d=$_.Name}; $p=if($_.Publisher -match 'O=\"?([^,\"]+)'){$matches[1]}elseif($_.Publisher -match 'CN=\"?([^,\"]+)'){$matches[1]}else{''};" +
                "[pscustomobject]@{Name=\"$d\";FullName=$_.PackageFullName;Publisher=$p;Version=\"$($_.Version)\";Folder=\"$($_.InstallLocation)\"} }); ConvertTo-Json -InputObject $l -Compress", 90000);
            int i = r.Item2.IndexOf('[');
            if (r.Item1 != 0 || i < 0) throw new Exception("Windows did not return the Store app list.");
            return Json.Read<List<StoreApp>>(r.Item2.Substring(i, r.Item2.LastIndexOf(']') - i + 1)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        public static string Remove(StoreApp a)
        {
            if (!Regex.IsMatch(a.FullName, @"^[\w.~-]+$")) return "Unexpected package name";
            var r = Cmd.PowerShell("try { Remove-AppxPackage -Package '" + a.FullName + "' -ErrorAction Stop } catch { Write-Output $_.Exception.Message; exit 1 }", 180000);
            return r.Item1 == 0 ? "" : r.Item2.Trim().Split('\n')[0];
        }
    }

    public class Extension { public string Name = "", Id = "", Version = "", Browser = "", Profile = "", ProfileDir = "", Folder = "", Exe = ""; public int Permissions; public bool AllSites; }
    public static class Extensions
    {
        public static List<Extension> Load()
        {
            var l = new List<Extension>();
            string loc = Paths.F(Environment.SpecialFolder.LocalApplicationData), roam = Paths.F(Environment.SpecialFolder.ApplicationData);
            Chromium(l, "Chrome", Path.Combine(loc, @"Google\Chrome\User Data"), "chrome.exe");
            Chromium(l, "Edge", Path.Combine(loc, @"Microsoft\Edge\User Data"), "msedge.exe");
            Chromium(l, "Brave", Path.Combine(loc, @"BraveSoftware\Brave-Browser\User Data"), "brave.exe");
            Chromium(l, "Vivaldi", Path.Combine(loc, @"Vivaldi\User Data"), "vivaldi.exe");
            foreach (string p in Scanner.Dirs(Path.Combine(roam, @"Mozilla\Firefox\Profiles")))
                try
                {
                    var j = Json.Read<Dictionary<string, object>>(File.ReadAllText(Path.Combine(p, "extensions.json")));
                    foreach (Dictionary<string, object> a in (IEnumerable)j["addons"])
                    {
                        if (S(a, "type") != "extension" || S(a, "location") != "app-profile") continue;
                        var loc2 = a["defaultLocale"] as Dictionary<string, object>;
                        l.Add(new Extension { Name = loc2 == null ? S(a, "id") : S(loc2, "name"), Id = S(a, "id"), Version = S(a, "version"), Browser = "Firefox", Profile = Path.GetFileName(p), ProfileDir = p, Folder = S(a, "path"), Exe = "firefox.exe" });
                    }
                }
                catch (Exception) { }
            return l.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        static string S(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : ""; }

        static void Chromium(List<Extension> l, string browser, string data, string exe)
        {
            if (!Directory.Exists(data)) return;
            Dictionary<string, object> names = null;
            try
            {
                var ls = Json.Read<Dictionary<string, object>>(File.ReadAllText(Path.Combine(data, "Local State")));
                names = (Dictionary<string, object>)((Dictionary<string, object>)ls["profile"])["info_cache"];
            }
            catch (Exception) { }
            foreach (string prof in Scanner.Dirs(data))
            {
                string pdir = Path.GetFileName(prof), pname = pdir;
                if (names != null && names.ContainsKey(pdir)) { string n = S((Dictionary<string, object>)names[pdir], "name"); if (n.Length > 0) pname = n; }
                foreach (string ext in Scanner.Dirs(Path.Combine(prof, "Extensions")))
                {
                    if (!Regex.IsMatch(Path.GetFileName(ext), "^[a-p]{32}$") || Path.GetFileName(ext) == "nmmhkkegccagdldgiimedpiccmgmieda") continue;   // skip Chrome's built-in payments component
                    string v = Scanner.Dirs(ext).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
                    if (v == null) continue;
                    try
                    {
                        var m = Json.Read<Dictionary<string, object>>(File.ReadAllText(Path.Combine(v, "manifest.json")));
                        string name = S(m, "name");
                        var msg = Regex.Match(name, "^__MSG_(.+)__$");
                        if (msg.Success)
                        {
                            var t = Json.Read<Dictionary<string, object>>(File.ReadAllText(Path.Combine(v, "_locales", S(m, "default_locale"), "messages.json")));
                            string key = t.Keys.FirstOrDefault(k => k.Equals(msg.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
                            if (key != null) name = S((Dictionary<string, object>)t[key], "message");
                        }
                        var perms = new List<string>();
                        foreach (string k in new[] { "permissions", "host_permissions" })
                            if (m.ContainsKey(k) && m[k] is IEnumerable) foreach (object o in (IEnumerable)m[k]) perms.Add(Convert.ToString(o));
                        l.Add(new Extension { Name = name, Id = Path.GetFileName(ext), Version = S(m, "version"), Browser = browser, Profile = pname, ProfileDir = pdir, Folder = ext, Exe = exe,
                            Permissions = perms.Count, AllSites = perms.Any(p => p == "<all_urls>" || p.StartsWith("*://*/") || p.StartsWith("http://*/") || p.StartsWith("https://*/")) });
                    }
                    catch (Exception) { }
                }
            }
        }
    }

    public class Update { public string Name = "", Id = "", Current = "", Latest = ""; }
    public static class Updates
    {
        public static List<Update> Load()
        {
            Tuple<int, string> r;
            try { r = Cmd.Run("winget.exe", "upgrade --source winget --disable-interactivity", 120000); }
            catch (Exception) { throw new Exception("winget (App Installer) isn't available on this PC."); }
            return Parse(r.Item2).Where(u => u.Latest.Length > 0).ToList();
        }
        public static List<Update> Parse(string text)
        {
            var l = new List<Update>();
            var lines = text.Split('\n').Select(x => { x = x.TrimEnd('\r', ' '); return x.Substring(x.LastIndexOf('\r') + 1); }).ToList();
            for (int i = 1; i < lines.Count; i++)
            {
                if (!Regex.IsMatch(lines[i], "^-{20,}$")) continue;
                var cols = Regex.Matches(lines[i - 1], @"\S+").Cast<Match>().Select(m => m.Index).ToList();
                if (cols.Count < 3) continue;
                for (int j = i + 1; j < lines.Count; j++)
                {
                    string s = lines[j];
                    if (s.Length <= cols[2] || s[cols[1] - 1] != ' ') break;
                    Func<int, string> c = n => { if (n >= cols.Count) return ""; int a = cols[n], b = n + 1 < cols.Count ? cols[n + 1] : s.Length; return a >= s.Length ? "" : s.Substring(a, Math.Min(b, s.Length) - a).Trim(); };
                    string id = c(1);
                    if (id.Length == 0 || id.Contains(" ")) break;
                    l.Add(new Update { Name = c(0), Id = id, Current = c(2), Latest = c(3) });
                }
            }
            return l.GroupBy(u => u.Id).Select(g => g.First()).ToList();
        }
        public static string Install(Update u)
        {
            if (!Regex.IsMatch(u.Id, @"^[\w.+-]+$")) return "Its ID was cut short by winget. Update it from the program itself.";
            var r = Cmd.Run("winget.exe", "upgrade --id " + u.Id + " --exact --source winget --silent --disable-interactivity --accept-package-agreements --accept-source-agreements", 1800000);
            return r.Item1 == 0 ? "" : "winget could not update it (code 0x" + r.Item1.ToString("X8") + ")";
        }
    }

    public class HealthItem { public string Title = "", Detail = "", Type = ""; public Leftover Item; public bool Sure; }
    public static class Health
    {
        public static List<HealthItem> Scan(List<InstalledApp> apps)
        {
            var l = new List<HealthItem>();
            foreach (var a in apps)
            {
                if (a.IsMsi) continue;
                string exe = Guard.Norm(Cmd.Parse(a.UninstallString).Item1);
                if (exe.Length == 0 || !Fixed(exe) || File.Exists(exe)) continue;
                if (a.Location.Length > 0 && Directory.Exists(a.Location)) continue;
                l.Add(new HealthItem { Title = a.Name, Detail = "Listed as installed, but its files are gone", Type = "Broken entry", Sure = true,
                    Item = new Leftover { Kind = Kind.RegistryKey, Hive = a.Hive, Path = a.KeyPath, App = a.Name } });
            }
            foreach (string f in Shortcuts.All())
            {
                string t = Shortcuts.Target(f);
                if (t.Length < 4 || !Fixed(t) || File.Exists(t) || Directory.Exists(t) || Guard.Inside(t, Paths.F(Environment.SpecialFolder.Windows))
                    || t.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                l.Add(new HealthItem { Title = Path.GetFileNameWithoutExtension(f), Detail = "Points to a missing file: " + t, Type = "Dead shortcut", Sure = true, Item = new Leftover { Kind = Kind.Shortcut, Path = f } });
            }
            string dl = Path.Combine(Paths.Profile, "Downloads");
            foreach (string f in Shortcuts.Files(dl, "*.*", 1))
            {
                string n = Path.GetFileName(f), e = Path.GetExtension(f).ToLowerInvariant();
                if (!(e == ".msi" || e == ".msix" || (e == ".exe" && Regex.IsMatch(n, "setup|install", RegexOptions.IgnoreCase)))) continue;
                var fi = new FileInfo(f);
                if (fi.LastWriteTime > DateTime.Now.AddDays(-30)) continue;
                l.Add(new HealthItem { Title = n, Detail = f, Type = "Old installer", Sure = false, Item = new Leftover { Kind = Kind.File, Path = f, Size = fi.Length } });
            }
            return l;
        }
        static bool Fixed(string p) { try { var d = new DriveInfo(p.Substring(0, 1)); return d.DriveType == DriveType.Fixed && d.IsReady; } catch (Exception) { return false; } }
    }

    public class Permission { public string App = "", What = "", Setting = ""; public bool Allowed; public DateTime? Last; }
    public static class Permissions
    {
        public static List<Permission> Load()
        {
            var l = new List<Permission>();
            foreach (var c in new[] { new[] { "webcam", "Camera", "ms-settings:privacy-webcam" }, new[] { "microphone", "Microphone", "ms-settings:privacy-microphone" }, new[] { "location", "Location", "ms-settings:privacy-location" } })
            {
                string root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + c[0];
                foreach (string s in Reg.Children("HKCU", root).Where(s => s != "NonPackaged")) Add(l, root + "\\" + s, Regex.Replace(s, "_.*$", ""), c);
                foreach (string s in Reg.Children("HKCU", root + @"\NonPackaged")) Add(l, root + @"\NonPackaged\" + s, Path.GetFileName(s.Replace('#', '\\')), c);
            }
            return l.OrderByDescending(p => p.Last ?? DateTime.MinValue).ToList();
        }
        static void Add(List<Permission> l, string key, string app, string[] c)
        {
            using (var k = Reg.Open("HKCU", key))
            {
                if (k == null) return;
                object v = k.GetValue("Value"), t = k.GetValue("LastUsedTimeStart"); DateTime? last = null;
                if (t is long && (long)t > 0) last = DateTime.FromFileTime((long)t);
                l.Add(new Permission { App = app, What = c[1], Setting = c[2], Allowed = v == null || Convert.ToString(v) == "Allow", Last = last });
            }
        }
    }

    public static class Shredder
    {
        /// Overwrites with random data, renames, deletes. Refuses protected locations and never follows links.
        public static string Shred(string path)
        {
            try
            {
                if (!Guard.SafePath(path)) return "Protected location";
                if (Directory.Exists(path))
                {
                    var d = new DirectoryInfo(path);
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return "Links are not shredded";
                    string bad = "";
                    foreach (var e in d.GetFileSystemInfos()) { string r = Shred(e.FullName); if (r.Length > 0) bad = r; }
                    if (bad.Length > 0) return bad;
                    d.Attributes = FileAttributes.Directory; d.Delete(false);
                    return "";
                }
                var f = new FileInfo(path);
                if (!f.Exists) return "Not found";
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0) return "Links and cloud files are not shredded";
                f.Attributes = FileAttributes.Normal;
                var buf = new byte[1 << 20];
                using (var rng = new RNGCryptoServiceProvider())
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    long left = s.Length;
                    while (left > 0) { rng.GetBytes(buf); int n = (int)Math.Min(left, buf.Length); s.Write(buf, 0, n); left -= n; }
                    s.Flush(true); s.SetLength(0);
                }
                string anon = Path.Combine(f.DirectoryName, Guid.NewGuid().ToString("N"));
                File.Move(path, anon); File.Delete(anon);
                return "";
            }
            catch (UnauthorizedAccessException) { return "Needs administrator, or is read-only"; }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
