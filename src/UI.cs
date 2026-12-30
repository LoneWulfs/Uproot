// Uproot window. One shell (MainWindow.xaml), one Page object per section.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Uproot
{
    public class Row : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(n)); }
        bool _c; ImageSource _i; string _c1 = "", _c2 = "", _c3 = "";
        public bool Checked { get { return _c; } set { if (_c == value) return; _c = value; Raise("Checked"); if (OnCheck != null) OnCheck(); } }
        public ImageSource Icon { get { return _i; } set { _i = value; Raise("Icon"); Raise("LetterVisible"); } }
        public string C1 { get { return _c1; } set { _c1 = value; Raise("C1"); } }
        public string C2 { get { return _c2; } set { _c2 = value; Raise("C2"); } }
        public string C3 { get { return _c3; } set { _c3 = value; Raise("C3"); } }
        public string Title { get; set; } public string Sub { get; set; }
        public object Tag; public IComparable S1, S2, S3; public bool CanCheck = true, HasIcon; public Action OnCheck;
        public string Letter { get { return string.IsNullOrEmpty(Title) ? "?" : Title.Substring(0, 1).ToUpper(); } }
        public Visibility LetterVisible { get { return _i == null ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility IconVisible { get { return HasIcon ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility SubVisible { get { return string.IsNullOrEmpty(Sub) ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility CheckVisible { get { return CanCheck ? Visibility.Visible : Visibility.Hidden; } }
    }

    public class Act
    {
        public string Label; public Func<List<Row>, Task> Run; public bool Primary, Always;    // Always = usable with nothing ticked
        public Act(string l, Func<List<Row>, Task> r, bool primary = false, bool always = false) { Label = l; Run = r; Primary = primary; Always = always; }
    }

    public class Page
    {
        public string Key, Nav, Glyph, Title, Blurb, Empty = "Nothing here.", Noun = "item", Loading = "Loading…";
        public string[] Cols = { "", "", "", "" }; public double[] W = { 130, 110, 90 };
        public Func<List<Row>> Load; public List<Act> Acts = new List<Act>();
        public List<Tuple<string, Func<Row, bool>>> Chips = new List<Tuple<string, Func<Row, bool>>>();
        public List<Row> Rows; public int Chip; public bool Checks = true; public Action After; public Func<List<UIElement>> Side;
        public int SortCol = -1; public bool Desc;
        public void AddChip(string n, Func<Row, bool> f) { Chips.Add(Tuple.Create(n, f)); }
    }

    public class Shell
    {
        public Window W; readonly Dictionary<string, Page> pages = new Dictionary<string, Page>(); Page cur; bool busy;
        ListView list; TextBox search; TextBlock status, empty; StackPanel actions, chips, side; ProgressBar bar; CheckBox all; GridView gv;
        List<InstalledApp> apps = new List<InstalledApp>();
        Snapshot monitorStart; string monitorName = ""; CancellationTokenSource stop; bool batchCheck;
        readonly CheckBox quiet = Opt("Quiet when supported", "Uses the program's silent uninstall when it has one"), restore = Opt("Create restore point", "Needs administrator. Windows allows one every 24 hours");
        static CheckBox Opt(string t, string tip) { return new CheckBox { Content = t, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) }; }
        T N<T>(string n) where T : class { return W.FindName(n) as T; }

        public Shell()
        {
            using (var s = typeof(Shell).Assembly.GetManifestResourceStream("MainWindow.xaml")) W = (Window)XamlReader.Load(s);
            list = N<ListView>("List"); search = N<TextBox>("Search"); status = N<TextBlock>("Status"); empty = N<TextBlock>("Empty"); actions = N<StackPanel>("Actions");
            chips = N<StackPanel>("Chips"); side = N<StackPanel>("SideTools"); bar = N<ProgressBar>("Busy"); all = N<CheckBox>("CheckAll"); gv = (GridView)list.View;
            try { W.Icon = Icons.FromFile(typeof(Shell).Assembly.Location, 0); } catch (Exception) { }
            search.TextChanged += (s, e) => { N<TextBlock>("SearchHint").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Filter(); };
            list.SizeChanged += (s, e) => Widths();
            list.KeyDown += (s, e) => { var r = list.SelectedItem as Row; if (e.Key == Key.Space && r != null && r.CanCheck && cur.Checks) { r.Checked = !r.Checked; e.Handled = true; } };
            list.MouseDoubleClick += (s, e) => { if (cur.Key == "check") { if (list.SelectedItem != null) OpenFinding(); return; } var r = list.SelectedItem as Row; if (r != null && r.CanCheck && cur.Checks && !(e.OriginalSource is System.Windows.Shapes.Path)) r.Checked = !r.Checked; };
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(HeaderClick));
            all.Click += (s, e) => { bool on = all.IsChecked == true; batchCheck = true; foreach (Row r in list.Items.Cast<Row>().ToList()) if (r.CanCheck) r.Checked = on; batchCheck = false; Count(); };
            N<TextBlock>("AdminText").Text = Uninstaller.IsAdmin ? "Running as administrator" : "Some system-wide leftovers need administrator rights.";
            var ab = N<Button>("AdminBtn"); ab.Visibility = Uninstaller.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
            ab.Click += (s, e) => { try { Process.Start(new ProcessStartInfo(typeof(Shell).Assembly.Location) { Verb = "runas", UseShellExecute = true }); W.Close(); } catch (Win32Exception) { status.Text = "Administrator prompt was declined."; } };
            N<TextBlock>("About").Text = "Version " + typeof(Shell).Assembly.GetName().Version.ToString(3) + " by Prajwal Khante";
            restore.IsEnabled = Uninstaller.IsAdmin; restore.IsChecked = Uninstaller.IsAdmin; ToolTipService.SetShowOnDisabled(restore, true);
            W.Closing += (s, e) => { if (busy && !Ask("Uproot is still working. Close it anyway?")) e.Cancel = true; };
            Build();
        }

        // ---------- shell ----------
        void Add(Page p)
        {
            pages[p.Key] = p;
            if (p.Nav == null) return;
            var rb = new RadioButton { Style = (Style)W.FindResource("Nav"), Content = p.Nav, Tag = p.Glyph };
            rb.Checked += (s, e) => { var t = Show(p.Key); };
            N<StackPanel>("NavPanel").Children.Add(rb);
            p.After = p.After ?? (() => { });
        }
        public void Select(string key) { foreach (RadioButton r in N<StackPanel>("NavPanel").Children) if ((string)r.Content == pages[key].Nav) r.IsChecked = true; }

        public async Task Show(string key, bool reload = false)
        {
            var p = pages[key]; cur = p;
            N<TextBlock>("PageTitle").Text = p.Title; N<TextBlock>("Blurb").Text = p.Blurb;
            search.Text = ""; chips.Children.Clear(); side.Children.Clear(); actions.Children.Clear(); all.IsChecked = false;
            for (int i = 0; i < 4; i++) { var h = new GridViewColumnHeader { Content = p.Cols[i], Tag = i }; gv.Columns[i + 1].Header = h; }
            gv.Columns[0].Width = p.Checks ? 36 : 0; Widths();
            for (int i = 0; i < p.Chips.Count; i++)
            {
                int n = i; var c = new RadioButton { Style = (Style)W.FindResource("Chip"), Content = p.Chips[i].Item1, IsChecked = i == p.Chip };
                c.Checked += (s, e) => { p.Chip = n; Filter(); }; chips.Children.Add(c);
            }
            if (p.Side != null) foreach (var e in p.Side()) side.Children.Add(e);
            foreach (var a in p.Acts) { var act = a; var b = new Button { Content = a.Label, Tag = a }; if (a.Primary) b.Style = (Style)W.FindResource("Primary"); b.Click += async (s, e) => await Do(act); actions.Children.Add(b); }
            list.ItemsSource = null; empty.Text = "";
            if (p.Rows == null || reload)
            {
                empty.Text = p.Loading; p.Rows = null; status.Text = ""; Buttons();
                try
                {
                    var rows = await Task.Run(() => p.Load());
                    Fill(p, rows);
                }
                catch (Exception ex) { if (cur == p) empty.Text = ex.Message; return; }
            }
            if (cur == p) Filter();
        }

        void Fill(Page p, List<Row> rows) { foreach (var r in rows) r.OnCheck = () => { if (!batchCheck) Count(); }; p.Rows = rows; if (p.After != null) p.After(); }

        void Filter()
        {
            if (cur == null || cur.Rows == null) return;
            string q = search.Text.Trim(); IEnumerable<Row> r = cur.Rows;
            if (cur.Chips.Count > 0) r = r.Where(cur.Chips[cur.Chip].Item2);
            if (q.Length > 0) r = r.Where(x => ((x.Title ?? "") + " " + x.Sub + " " + x.C1).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0);
            if (cur.SortCol >= 0)
            {
                Func<Row, IComparable> k = x => cur.SortCol == 0 ? x.Title : cur.SortCol == 1 ? (x.S1 ?? x.C1) : cur.SortCol == 2 ? (x.S2 ?? x.C2) : (x.S3 ?? x.C3);
                r = cur.Desc ? r.OrderByDescending(k) : r.OrderBy(k);
            }
            var l = r.ToList(); list.ItemsSource = l;
            empty.Text = l.Count > 0 ? "" : cur.Rows.Count == 0 ? cur.Empty : "No matches.";
            Count();
        }
        void HeaderClick(object s, RoutedEventArgs e)
        {
            var h = e.OriginalSource as GridViewColumnHeader; if (h == null || !(h.Tag is int)) return;
            int c = (int)h.Tag; if (cur.SortCol == c) cur.Desc = !cur.Desc; else { cur.SortCol = c; cur.Desc = c > 0 && cur.Rows != null && cur.Rows.Any(r => (c == 1 ? r.S1 : c == 2 ? r.S2 : r.S3) != null); }
            foreach (var col in gv.Columns.Skip(1)) { var x = (GridViewColumnHeader)col.Header; int i = (int)x.Tag; x.Content = cur.Cols[i] + (i == cur.SortCol && cur.Cols[i].Length > 0 ? (cur.Desc ? " ↓" : " ↑") : ""); }
            Filter();
        }
        void Widths()
        {
            if (cur == null || list.ActualWidth < 100) return;
            double left = list.ActualWidth - 26 - (cur.Checks ? 36 : 0);
            for (int i = 0; i < 3; i++) { gv.Columns[i + 2].Width = cur.W[i]; left -= cur.W[i]; }
            gv.Columns[1].Width = Math.Max(160, left);
        }
        // Only ticked rows that are visible are acted on, so a filter can never hide something you are about to remove.
        List<Row> Ticked() { return cur == null || !cur.Checks ? new List<Row>() : list.Items.Cast<Row>().Where(r => r.Checked).ToList(); }
        void Count()
        {
            if (busy || cur == null || cur.Rows == null) return;
            int n = list.Items.Count, t = Ticked().Count;
            status.Text = Plural(n, cur.Noun) + (t > 0 ? ", " + t + " selected" : ""); Buttons();
        }
        void Buttons()
        {
            bool any = Ticked().Count > 0;
            foreach (Button b in actions.Children) { var a = (Act)b.Tag; b.IsEnabled = !busy && (a.Always || any); }
            foreach (UIElement u in side.Children) if (u != restore) u.IsEnabled = !busy;
            foreach (UIElement u in N<StackPanel>("NavPanel").Children) u.IsEnabled = !busy;
            foreach (UIElement u in chips.Children) u.IsEnabled = !busy;
            list.IsEnabled = !busy; search.IsEnabled = !busy;
        }
        static string Plural(int n, string w) { return n + " " + (n == 1 ? w : w.EndsWith("y") ? w.Substring(0, w.Length - 1) + "ies" : w + "s"); }
        void Working(string text) { busy = true; status.Text = text; bar.Visibility = Visibility.Visible; Buttons(); }
        void Say(string text) { W.Dispatcher.Invoke(() => status.Text = text); }
        void Done(string text) { busy = false; bar.Visibility = Visibility.Collapsed; Count(); if (text != null) status.Text = text; }
        async Task Do(Act a)
        {
            if (busy) return;
            try { await a.Run(Ticked()); } catch (Exception ex) { Done("Something went wrong: " + ex.Message); }
        }
        bool Ask(string q) { return MessageBox.Show(W, q, "Uproot", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes; }
        static string Names_(IEnumerable<string> n) { var l = n.ToList(); return string.Join("\n", l.Take(12).Select(x => "•  " + x)) + (l.Count > 12 ? "\n…and " + (l.Count - 12) + " more" : ""); }
        static void OpenPath(string p) { Process.Start(new ProcessStartInfo("explorer.exe", File.Exists(p) ? "/select,\"" + p + "\"" : "\"" + p + "\"") { UseShellExecute = true }); }
        static string Day(DateTime? d) { return d == null ? "" : (d.Value.Kind == DateTimeKind.Utc ? d.Value.ToLocalTime() : d.Value).ToString("d MMM yyyy"); }   // saved JSON dates come back as UTC

        // ---------- pages ----------
        void Build()
        {
            var p = new Page { Key = "check", Nav = "Checkup", Glyph = "\uE73E", Title = "Checkup", Noun = "result", Checks = false, Blurb = "Looks at memory, storage, startup, updates and restarts, and puts the most useful fixes first. It changes nothing by itself.", Cols = new[] { "Result", "Priority", "Could free", "" }, W = new double[] { 130, 140, 0 }, Loading = "Checking your PC. This takes a minute or two…" };
            p.Load = RunCheckup;
            p.AddChip("All", r => true); p.AddChip("To do", r => ((Finding)r.Tag).Level != Level.Good); p.AddChip("Good", r => ((Finding)r.Tag).Level == Level.Good);
            p.Acts.Add(new Act("Check again", async r => { foreach (string k in new[] { "space", "mem", "start", "upd" }) pages[k].Rows = null; await Show("check", true); }, false, true));
            p.Acts.Add(new Act("Show me", r => { OpenFinding(); return Task.FromResult(0); }, true, true)); Add(p);

            p = new Page { Key = "apps", Nav = "Programs", Glyph = "\uE71D", Title = "Programs", Noun = "program", Blurb = "Tick programs to remove them, or click one and choose Show files to see everything attached to it.", Cols = new[] { "Name", "Publisher", "Installed", "Size" }, W = new double[] { 180, 110, 86 } };
            p.Load = LoadApps; p.After = FillApps;
            p.AddChip("All", r => true);
            p.AddChip("Recently installed", r => ((InstalledApp)r.Tag).Installed > DateTime.Now.AddDays(-30));
            p.AddChip("Large", r => ((InstalledApp)r.Tag).Size >= 500L << 20);
            p.AddChip("Rarely used", r => ((InstalledApp)r.Tag).LastUsed < DateTime.Now.AddDays(-90));
            p.AddChip("Bundled", r => ((InstalledApp)r.Tag).Bundled);
            p.Side = () => new List<UIElement> { quiet, restore };
            p.Acts.Add(new Act("Refresh", async r => await Show("apps", true), false, true));
            p.Acts.Add(new Act("Show files", r => ShowFiles(list.SelectedItem as Row ?? r.FirstOrDefault()), false, true));
            p.Acts.Add(new Act("Force uninstall", ForceTicked));
            p.Acts.Add(new Act("Uninstall", Uninstall, true));
            Add(p);

            p = new Page { Key = "space", Nav = "Free up space", Glyph = "\uEDA2", Title = "Free up space", Noun = "suggestion", Cols = new[] { "What", "Advice", "Type", "Size" }, W = new double[] { 120, 150, 86 }, Loading = "Checking your drive. This can take a minute or two…", Empty = "Nothing worth clearing was found." };
            var space = p; p.Blurb = "Finds what is using your storage and suggests what to clear. Nothing is ticked for you.";
            p.Load = () => Storage.Scan(Inventory.Load(), t => { }).Select(i => new Row { Title = i.Title, Sub = i.Detail, C1 = i.Group, C2 = i.Type, C3 = Disk.Text(i.Size), S3 = i.Size, Tag = i, CanCheck = i.Action != Clean.Tip }).ToList();
            p.After = () => SpaceSummary(space);
            foreach (string t in new[] { "All", StorageItem.Safe, StorageItem.Review, StorageItem.Tip }) { string x = t; p.AddChip(x == StorageItem.Tip ? "Tips" : x, r => x == "All" || r.C1 == x); }
            p.Acts.Add(new Act("Scan again", async r => await Show("space", true), false, true));
            p.Acts.Add(new Act("Open location", r => { var i = Sel<StorageItem>(); if (i != null) { if (File.Exists(i.Path) || Directory.Exists(i.Path)) OpenPath(i.Path); else status.Text = "This item has no folder to open."; } return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Tick safe items", r => { batchCheck = true; foreach (Row x in list.Items) if (x.CanCheck) x.Checked = ((StorageItem)x.Tag).Group == StorageItem.Safe; batchCheck = false; Count(); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Clear selected", ClearSpace, true)); Add(p);

            p = new Page { Key = "mem", Nav = "Memory", Glyph = "\uE950", Title = "Memory", Noun = "program", Cols = new[] { "Program", "Trust", "In RAM", "Total" }, W = new double[] { 140, 86, 86 }, Loading = "Checking what is running and who made it. The first check can take half a minute…", Empty = "Nothing to show." };
            var mem = p; p.Blurb = "Shows what is running, how much memory it holds and whether it looks legitimate.";
            p.Load = () => Memory.Scan().Select(g => new Row { Title = g.Name + (g.Procs.Count > 1 ? "  (" + g.Procs.Count + ")" : ""), Sub = g.Keep.Length > 0 ? g.Keep : g.Hint, C1 = TrustText(g.Trust), S1 = -(int)g.Trust, C2 = Disk.Text(g.Ram), S2 = g.Ram, C3 = Disk.Text(g.Total), S3 = g.Total, Tag = g, CanCheck = g.CanClose }).ToList();
            p.After = () => MemorySummary(mem);
            p.AddChip("Can be closed", r => ((Running)r.Tag).CanClose); p.AddChip("In the background", r => ((Running)r.Tag).CanClose && !((Running)r.Tag).Window);
            p.AddChip("Worth checking", r => ((Running)r.Tag).Trust < Trust.Verified); p.AddChip("All", r => true);
            p.Side = () => { var b = new Button { Content = "Startup…", ToolTip = "Choose what starts with Windows", Margin = new Thickness(0) }; b.Click += (s, e) => Select("start"); return new List<UIElement> { b }; };
            p.Acts.Add(new Act("Refresh", async r => await Show("mem", true), false, true));
            p.Acts.Add(new Act("Details", r => { var g = Sel<Running>(); if (g != null) MemoryDetails(g); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Scan file", ScanFile, false, true));
            p.Acts.Add(new Act("Tick suggestions", r => { mem.Chip = 0; ((RadioButton)chips.Children[0]).IsChecked = true; batchCheck = true; int n = 0; foreach (Row x in list.Items) if (x.CanCheck) { x.Checked = ((Running)x.Tag).Suggested; if (x.Checked) n++; } batchCheck = false; Count(); if (n == 0) status.Text = "Nothing obvious to close. Look at the largest programs instead."; return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Close selected", CloseRunning, true)); Add(p);

            p = new Page { Key = "start", Nav = "Startup", Glyph = "\uE7E8", Title = "Startup", Noun = "item", Cols = new[] { "Program", "Now", "Advice", "Memory" }, W = new double[] { 70, 120, 86 }, Loading = "Checking what starts with Windows…", Empty = "Nothing starts with Windows." };
            var start = p; p.Blurb = "What starts with Windows. Turning something off only stops it from starting by itself, and you can turn it back on at any time.";
            p.Load = () => Startup.List(Memory.Scan()).Select(i => new Row { Title = i.Name, Sub = (i.Keep.Length > 0 && i.Kind != StartKind.Package ? i.Keep : i.Hint) + "  " + i.From, C1 = i.On ? "On" : "Off", C2 = i.On ? AdviceText(i.Advice) : "", S2 = (int)i.Advice, C3 = Disk.Text(i.Memory), S3 = i.Memory, Tag = i, CanCheck = i.Keep.Length == 0 }).ToList();
            p.AddChip("On", r => ((StartupItem)r.Tag).On); p.AddChip("Can turn off", r => { var i = (StartupItem)r.Tag; return i.On && i.Keep.Length == 0 && i.Advice == StartAdvice.CanTurnOff; }); p.AddChip("Off", r => !((StartupItem)r.Tag).On); p.AddChip("All", r => true);
            p.Side = () => { var b = new Button { Content = "Windows Settings…", ToolTip = "Turn Windows apps on or off there", Margin = new Thickness(0) }; b.Click += (s, e) => Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); return new List<UIElement> { b }; };
            p.Acts.Add(new Act("Refresh", async r => await Show("start", true), false, true));
            p.Acts.Add(new Act("Details", r => { var i = Sel<StartupItem>(); if (i != null) StartupDetails(i); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Tick suggestions", r => { ((RadioButton)chips.Children[0]).IsChecked = true; batchCheck = true; int n = 0; foreach (Row x in list.Items) if (x.CanCheck) { x.Checked = ((StartupItem)x.Tag).Advice == StartAdvice.CanTurnOff; if (x.Checked) n++; } batchCheck = false; Count(); if (n == 0) status.Text = "Nothing obvious to turn off."; return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Turn on", r => SetStartup(r, true)));
            p.Acts.Add(new Act("Turn off", r => SetStartup(r, false), true)); Add(p);

            p = new Page { Key = "get", Nav = "Get apps", Glyph = "\uE896", Title = "Get apps", Noun = "app", Blurb = "Free apps you don't have yet, picked to suit this PC. For anything else, type a name in Search and choose Search winget.", Cols = new[] { "Name", "For", "", "" }, W = new double[] { 130, 100, 0 }, Loading = "Checking what you already have…", Empty = "You already have everything on the list." };
            p.Load = () => Catalog.Load().Select(GetRow).ToList();
            p.AddChip("Suggested for you", r => ((Suggestion)r.Tag).ForYou); p.AddChip("All", r => true);
            foreach (string t in new[] { "Security", "Storage", "Media", "Everyday", "Developer" }) { string x = t; p.AddChip(x, r => r.C1 == x); }
            p.Acts.Add(new Act("Search winget", SearchApps, false, true));
            p.Acts.Add(new Act("Install", InstallApps, true)); Add(p);

            p = new Page { Key = "store", Nav = "Windows apps", Glyph = "\uE719", Title = "Windows apps", Noun = "app", Blurb = "Apps from the Microsoft Store and ones that came with Windows. Apps Windows depends on aren't listed.", Cols = new[] { "Name", "Publisher", "Version", "" }, W = new double[] { 220, 150, 0 } };
            p.Load = () => StoreApps.Load().Select(a => new Row { Title = a.Name, Sub = a.FullName, C1 = a.Publisher, C2 = a.Version, Tag = a }).ToList();
            p.Acts.Add(new Act("Refresh", async r => await Show("store", true), false, true));
            p.Acts.Add(new Act("Remove", RemoveStore, true)); Add(p);

            p = new Page { Key = "ext", Nav = "Browser extensions", Glyph = "\uE774", Title = "Browser extensions", Noun = "extension", Checks = false, Blurb = "Browsers only allow removal from inside the browser. Select one, and Uproot opens the right profile and copies the address of its removal page.", Cols = new[] { "Name", "Browser", "Profile", "Access" }, W = new double[] { 90, 150, 110 } };
            p.Load = () => Extensions.Load().Select(e => new Row { Title = e.Name, Sub = e.Id, C1 = e.Browser, C2 = e.Profile, C3 = e.Browser == "Firefox" ? "" : e.AllSites ? "All websites" : "Limited", Tag = e }).ToList();
            p.AddChip("All", r => true); p.AddChip("Can access all websites", r => ((Extension)r.Tag).AllSites);
            p.Empty = "No extensions found in Chrome, Edge, Brave, Vivaldi or Firefox.";
            p.Acts.Add(new Act("Open folder", r => { var e = Sel<Extension>(); if (e != null) OpenPath(e.Folder); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Remove in browser", RemoveExt, true, true)); Add(p);

            p = new Page { Key = "upd", Nav = "Software updates", Glyph = "\uE895", Title = "Software updates", Noun = "update", Blurb = "Newer versions available through winget, Microsoft's package manager.", Cols = new[] { "Name", "Installed", "Available", "" }, W = new double[] { 160, 160, 0 }, Empty = "Everything winget knows about is up to date." };
            p.Load = () => Updates.Load().Select(u => new Row { Title = u.Name, Sub = u.Id, C1 = u.Current, C2 = u.Latest, Tag = u, CanCheck = !u.Id.Contains("…") }).ToList();
            p.Acts.Add(new Act("Check again", async r => await Show("upd", true), false, true));
            p.Acts.Add(new Act("Update", DoUpdates, true)); Add(p);

            p = new Page { Key = "health", Nav = "Software health", Glyph = "\uE9D9", Title = "Software health", Noun = "issue", Blurb = "Broken program entries, shortcuts to missing files, and installers in Downloads older than 30 days.", Cols = new[] { "Name", "Issue", "Size", "" }, W = new double[] { 130, 90, 0 }, Empty = "No problems found." };
            p.Load = () => Health.Scan(Inventory.Load()).Select(h => new Row { Title = h.Title, Sub = h.Detail, C1 = h.Type, C2 = Disk.Text(h.Item.Size), S2 = h.Item.Size, Tag = h.Item, Checked = false }).ToList();
            foreach (string t in new[] { "All", "Broken entry", "Dead shortcut", "Old installer" }) { string x = t; p.AddChip(x, r => x == "All" || r.C1 == x); }
            p.Acts.Add(new Act("Scan again", async r => await Show("health", true), false, true));
            p.Acts.Add(new Act("Fix selected", async r => await RemoveItems(r, "Software health", "health"), true)); Add(p);

            p = new Page { Key = "perm", Nav = "App permissions", Glyph = "\uE72E", Title = "App permissions", Noun = "permission", Checks = false, Blurb = "Which apps have asked for your camera, microphone or location. Changes are made in Windows Settings.", Cols = new[] { "App", "Uses", "Status", "Last used" }, W = new double[] { 110, 90, 120 } };
            p.Load = () => Permissions.Load().Select(x => new Row { Title = x.App, C1 = x.What, C2 = x.Allowed ? "Allowed" : "Blocked", C3 = Day(x.Last), S3 = x.Last ?? DateTime.MinValue, Tag = x }).ToList();
            foreach (string t in new[] { "All", "Camera", "Microphone", "Location" }) { string x = t; p.AddChip(x, r => x == "All" || r.C1 == x); }
            p.Acts.Add(new Act("Change in Settings", r => { var x = Sel<Permission>(); if (x != null) Process.Start(new ProcessStartInfo(x.Setting) { UseShellExecute = true }); return Task.FromResult(0); }, true, true)); Add(p);

            p = new Page { Key = "mon", Nav = "Install monitor", Glyph = "\uE7B3", Title = "Install monitor", Noun = "log", Checks = false, Blurb = "Start before installing something and finish afterwards. Uproot records what changed, so a later uninstall can be more thorough.", Cols = new[] { "Program", "Recorded", "Changes", "" }, W = new double[] { 130, 90, 0 }, Empty = "No installs recorded yet.\nChoose Start, install a program, then choose Finish." };
            p.Load = () => MonitorLog.All().Select(m => new Row { Title = m.Name, Sub = m.Programs.Count > 1 ? "Installed " + m.Programs.Count + " programs at once" : "", C1 = Day(m.When), S1 = m.When, C2 = m.Added.Count.ToString(), S2 = m.Added.Count, Tag = m }).ToList();
            p.Acts.Add(new Act("View changes", r => { var m = Sel<MonitorLog>(); if (m != null) MessageBox.Show(W, m.Added.Count == 0 ? "No folder, shortcut or registry changes were recorded." : Names_(m.Added.Select(a => a.Display)), m.Name); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Run installer…", async r => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Installers|*.exe;*.msi" }; if (d.ShowDialog(W) != true) return; if (monitorStart == null) await MonStart(); monitorName = Path.GetFileNameWithoutExtension(d.FileName); Process.Start(new ProcessStartInfo(d.FileName) { UseShellExecute = true }); }, false, true));
            p.Acts.Add(new Act("Start", async r => { if (monitorStart == null) await MonStart(); else await MonFinish(); }, true, true));
            p.Side = () => { W.Dispatcher.BeginInvoke(new Action(MonLabel)); return new List<UIElement>(); }; Add(p);

            p = new Page { Key = "shred", Nav = "File shredder", Glyph = "\uE75C", Title = "File shredder", Noun = "item", Blurb = "Overwrites files before deleting them. This can't be undone. On SSDs, traces may survive in spare areas of the drive; use BitLocker for full protection.", Cols = new[] { "Name", "Type", "Size", "" }, W = new double[] { 90, 100, 0 }, Empty = "Add files or a folder to shred." };
            var sp = p; p.Load = () => new List<Row>();
            p.Acts.Add(new Act("Add folder…", r => { using (var d = new System.Windows.Forms.FolderBrowserDialog()) if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) AddShred(sp, d.SelectedPath); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Add files…", r => { var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true }; if (d.ShowDialog(W) == true) foreach (string f in d.FileNames) AddShred(sp, f); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Shred", Shred, true)); Add(p);

            p = new Page { Key = "hist", Nav = "History", Glyph = "\uE81C", Title = "History", Noun = "entry", Checks = false, Blurb = "What Uproot has removed. Registry items are saved first and can be put back. Files are in the Recycle Bin.", Cols = new[] { "Name", "Date", "Result", "Leftovers" }, W = new double[] { 120, 170, 90 }, Empty = "Nothing removed yet." };
            p.Load = () => HistoryItem.All().Select(h => new Row { Title = h.Name, Sub = h.Version, C1 = Day(h.When), S1 = h.When, C2 = h.Result, C3 = h.Items > 0 ? h.Items.ToString() : "", Tag = h }).ToList();
            p.Acts.Add(new Act("Open backup folder", r => { OpenPath(Paths.Backups); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Restore registry items", RestoreReg, true, true)); Add(p);

            p = new Page { Key = "force", Nav = "Force uninstall", Glyph = "\uE74D", Title = "Force uninstall", Noun = "option", Checks = false, Blurb = "For programs that won't uninstall. Point Uproot at the program and review everything it finds before removing it.", Cols = new[] { "Three ways to choose", "", "", "" }, W = new double[] { 0, 0, 0 } };
            p.Load = () => new List<Row> {
                new Row { Title = "Drag the target button onto the program's window", Sub = "Hold the button, move to the window, let go. Works for any open desktop program." },
                new Row { Title = "Choose the program's folder or .exe file", Sub = "Useful when it no longer appears in the Programs list." },
                new Row { Title = "Tick it in Programs and choose Force uninstall there", Sub = "Skips the program's own uninstaller." } };
            p.Side = () => { W.Dispatcher.BeginInvoke(new Action(HookTarget)); return new List<UIElement>(); };
            p.Acts.Add(new Act("Choose folder…", async r => { string f = null; using (var d = new System.Windows.Forms.FolderBrowserDialog()) if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) f = d.SelectedPath; if (f != null) await ForcePath(f); }, false, true));
            p.Acts.Add(new Act("Choose .exe…", async r => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Programs|*.exe" }; if (d.ShowDialog(W) == true) await ForcePath(Path.GetDirectoryName(d.FileName)); }, false, true));
            p.Acts.Add(new Act("Target: drag me", r => Task.FromResult(0), true, true)); Add(p);
        }
        T Sel<T>() where T : class { var r = list.SelectedItem as Row; var t = r == null ? null : r.Tag as T; if (t == null) status.Text = "Select a row first."; return t; }

        List<Row> LoadApps()
        {
            apps = Inventory.Load();
            return apps.Select(a => new Row { Title = a.Name, Sub = (a.Version + (a.LastUsed != null ? "   Last opened " + Day(a.LastUsed) : "")).Trim(), C1 = a.Publisher, C2 = Day(a.Installed), S2 = a.Installed ?? DateTime.MinValue, C3 = Disk.Text(a.Size), S3 = a.Size, Tag = a, HasIcon = true }).ToList();
        }
        void FillApps()
        {
            var rows = pages["apps"].Rows;
            Task.Run(() =>
            {
                foreach (var r in rows) { var i = Icons.For((InstalledApp)r.Tag); if (i != null) { var row = r; W.Dispatcher.BeginInvoke(new Action(() => row.Icon = i), DispatcherPriority.Background); } }
                foreach (var r in rows)
                {
                    var a = (InstalledApp)r.Tag;
                    if (a.Size > 0 || a.Location.Length == 0 || !Directory.Exists(a.Location)) continue;
                    long s = Disk.Size(a.Location); a.Size = s; var row = r;
                    W.Dispatcher.BeginInvoke(new Action(() => { row.S3 = s; row.C3 = Disk.Text(s); }), DispatcherPriority.Background);
                }
            });
        }

        // ---------- uninstall ----------
        async Task Uninstall(List<Row> rows)
        {
            var sel = rows.Select(r => (InstalledApp)r.Tag).ToList();
            if (!Ask("Uninstall " + Plural(sel.Count, "program") + "?\n\n" + Names_(sel.Select(a => a.Name)))) return;
            bool q = quiet.IsChecked == true; var gone = new List<InstalledApp>(); var notes = new List<string>();
            stop = new CancellationTokenSource(); var skip = new Button { Content = "Stop waiting", ToolTip = "Moves on without closing the uninstaller" };
            skip.Click += (s, e) => stop.Cancel();
            Working("Preparing…"); actions.Children.Insert(0, skip); skip.Tag = new Act("", null, false, true);
            try
            {
                if (restore.IsChecked == true && Uninstaller.IsAdmin) { status.Text = "Creating a restore point…"; string m = await Task.Run(() => Uninstaller.RestorePoint(sel[0].Name)); if (m.Length > 0) notes.Add(m); }
                for (int i = 0; i < sel.Count; i++)
                {
                    var a = sel[i]; status.Text = "Uninstalling " + a.Name + " (" + (i + 1) + " of " + sel.Count + "). Follow its own window if one opens.";
                    stop = new CancellationTokenSource(); skip.IsEnabled = true; var token = stop.Token; string detail = "";
                    var res = await Task.Run(() => Uninstaller.Run(a, q, token, out detail));
                    HistoryItem.Add(new HistoryItem { Name = a.Name, Version = a.Version, When = DateTime.Now, Result = res == Outcome.Removed ? "Uninstalled" : res == Outcome.StillInstalled ? "Not confirmed" : res == Outcome.Declined ? "Declined" : "Failed" });
                    if (res == Outcome.Removed) gone.Add(a); else notes.Add(a.Name + ": " + detail);
                }
            }
            finally { actions.Children.Remove(skip); }
            pages["apps"].Rows = null; pages["hist"].Rows = null;
            if (notes.Count > 0) MessageBox.Show(W, string.Join("\n\n", notes), "Uproot");
            if (gone.Count > 0) await Review(gone, false); else { Done(null); await Show("apps", true); }
        }

        async Task ForceTicked(List<Row> rows)
        {
            var sel = rows.Select(r => (InstalledApp)r.Tag).ToList();
            if (Ask("Skip the normal uninstaller for " + Plural(sel.Count, "program") + "?\n\n" + Names_(sel.Select(a => a.Name)) + "\n\nUse this only if normal uninstalling fails. You'll review what's found before anything is removed.")) await Review(sel, true);
        }
        async Task ForcePath(string dir)
        {
            dir = Guard.Norm(dir);
            if (!Guard.SafePath(dir)) { MessageBox.Show(W, "That is a Windows, shared or personal folder, so Uproot won't remove it:\n\n" + dir, "Uproot"); return; }
            var inv = await Task.Run(() => Inventory.Load());
            var hit = inv.Where(a => a.Location.Length > 0 && Guard.Inside(dir, a.Location)).OrderByDescending(a => a.Location.Length).FirstOrDefault();
            if (hit != null)
            {
                if (Uninstaller.CanUninstall(hit) && Ask(hit.Name + " has its own uninstaller, which is the safer choice.\n\nShow it in Programs instead?")) { await Find(hit); return; }
                await Review(new List<InstalledApp> { hit }, true); return;
            }
            await Review(new List<InstalledApp> { new InstalledApp { Name = Path.GetFileName(dir), Location = dir, LocationCertain = true, Hive = "HKCU", KeyPath = @"Software\Uproot-unregistered\none" } }, true);
        }
        async Task Find(InstalledApp a) { Select("apps"); await Show("apps"); while (pages["apps"].Rows == null) await Task.Delay(50); pages["apps"].Chip = 0; await Show("apps"); search.Text = a.Name; }

        async Task Review(List<InstalledApp> gone, bool forced)
        {
            Working("Looking for leftovers…");
            if (forced)
            {
                var run = await Task.Run(() => gone.SelectMany(a => Uninstaller.RunningFrom(a.Location)).ToList());
                if (run.Count > 0 && Ask("These are still running and will block removal. Close them now? Unsaved work in them will be lost.\n\n" + Names_(run.Select(p => p.ProcessName).Distinct())))
                    foreach (var p in run) try { p.Kill(); p.WaitForExit(3000); } catch (Exception) { }
            }
            var rows = await Task.Run(() =>
            {
                var left = Inventory.Load().Where(o => !gone.Any(g => g.Id == o.Id)).ToList(); var l = new List<Leftover>();
                foreach (var a in gone) { Say("Looking for leftovers from " + a.Name + "…"); l.AddRange(Scanner.Scan(a, left)); }
                return l.GroupBy(x => x.Kind + x.Display.ToLowerInvariant()).Select(g => g.First()).Select(x => new Row { Title = x.Display, Sub = gone.Count > 1 ? x.App : "", C1 = Label(x.Kind), C2 = x.Why, C3 = Disk.Text(x.Size), S3 = x.Size, Tag = x, Checked = x.Sure }).ToList();
            });
            string who = gone.Count == 1 ? gone[0].Name : Plural(gone.Count, "program");
            if (rows.Count == 0) { Done(null); await Show("apps", true); status.Text = forced ? "Nothing removable was found for " + who + "." : who + " uninstalled. No leftovers found."; return; }
            var p2 = new Page { Key = "review", Title = forced ? "Review what will be removed" : "Leftovers from " + who, Noun = "item", Cols = new[] { "Location", "Type", "Why it's listed", "Size" }, W = new double[] { 110, 220, 76 },
                Blurb = "Ticked items clearly belong to " + who + ". Unticked ones are only possible matches, so check them first. Folders may hold its settings and saved data.", Load = () => rows };
            p2.AddChip("All", r => true); p2.AddChip("Clear matches", r => ((Leftover)r.Tag).Sure); p2.AddChip("Possible matches", r => !((Leftover)r.Tag).Sure);
            p2.Acts.Add(new Act("Open location", r => { var x = Sel<Leftover>(); if (x != null) { if (x.Kind == Kind.Folder || x.Kind == Kind.File || x.Kind == Kind.Shortcut) OpenPath(x.Path); else status.Text = "Only files and folders can be opened."; } return Task.FromResult(0); }, false, true));
            p2.Acts.Add(new Act("Keep all", async r => { Select("apps"); await Show("apps", true); }, false, true));
            p2.Acts.Add(new Act("Remove selected", async r => await RemoveItems(r, who, "apps"), true));
            pages["review"] = p2; foreach (RadioButton r in N<StackPanel>("NavPanel").Children) r.IsChecked = false;
            Done(null); await Show("review");
        }
        static string Label(Kind k) { return k == Kind.RegistryKey ? "Registry key" : k == Kind.RegistryValue ? "Registry value" : k == Kind.Task ? "Scheduled task" : k.ToString(); }

        async Task RemoveItems(List<Row> rows, string who, string back)
        {
            var items = rows.Select(r => (Leftover)r.Tag).ToList();
            if (!Ask("Remove " + Plural(items.Count, "item") + "?\n\nFiles go to the Recycle Bin. Registry items, services and tasks are backed up first.")) return;
            Working("Removing…"); string dir = Path.Combine(Paths.Backups, DateTime.Now.ToString("yyyyMMdd-HHmmss")); var bad = new List<string>(); long freed = 0; int ok = 0;
            // Services and tasks first, so they can't hold files open.
            await Task.Run(() => { foreach (var x in items.OrderBy(i => i.Kind == Kind.Service ? 0 : i.Kind == Kind.Task ? 1 : 2)) { Say("Removing " + x.Display); string e = Remover.Remove(x, dir); if (e.Length == 0) { ok++; freed += x.Size; } else bad.Add(x.Display + "\n    " + e); } });
            HistoryItem.Add(new HistoryItem { Name = who, When = DateTime.Now, Result = bad.Count == 0 ? "Leftovers removed" : "Partly removed", Items = ok, Freed = freed, Backup = Directory.Exists(dir) ? dir : "" });
            pages["hist"].Rows = null; Done(null);
            if (bad.Count > 0) MessageBox.Show(W, Plural(bad.Count, "item") + " could not be removed:\n\n" + Names_(bad), "Uproot");
            if (back != "health") Select(back);
            await Show(back, true);
            status.Text = Plural(ok, "item") + " removed" + (freed > 0 ? ", " + Disk.Text(freed) + " moved to the Recycle Bin. Empty it to free the space." : ".");
        }

        // ---------- checkup and startup ----------
        List<Row> RunCheckup()
        {
            // Runs the real pages' own scans, so opening a result shows the same numbers at once. Startup reads the Memory list, so it goes second.
            var f = new CheckupFacts(); var d = Storage.SystemDrive(); f.DiskFree = d.AvailableFreeSpace; f.DiskTotal = d.TotalSize; f.UptimeDays = Checkup.UptimeDays(); f.RestartPending = Checkup.RestartPending();
            Func<string, string, List<Row>> run = (key, area) => { try { var rows = pages[key].Rows ?? pages[key].Load(); W.Dispatcher.Invoke(() => Fill(pages[key], rows)); return rows; } catch (Exception) { lock (f) f.Failed.Add(area); return new List<Row>(); } };
            Parallel.Invoke(
                () => { foreach (var i in run("space", "Storage").Select(r => (StorageItem)r.Tag)) if (i.Group == StorageItem.Safe) f.SafeToClear += i.Size; else if (i.Group == StorageItem.Review) f.ToReview += i.Size; },
                () => f.Updates = run("upd", "Updates").Count,
                () =>
                {
                    var g = run("mem", "Memory").Select(r => (Running)r.Tag).ToList(); f.Memory = Memory.State(); f.Suspicious = g.Count(x => x.Trust == Trust.Suspicious); f.SuggestedMemory = g.Where(x => x.Suggested).Sum(x => x.Total);
                    var b = g.Where(x => x.CanClose).OrderByDescending(x => x.Total).FirstOrDefault(); if (b != null) { f.Biggest = b.Name; f.BiggestSize = b.Total; }
                    var s = run("start", "Startup").Select(r => (StartupItem)r.Tag).Where(i => i.On).ToList(); f.StartupOn = s.Count; var o = s.Where(i => i.Keep.Length == 0 && i.Advice == StartAdvice.CanTurnOff).ToList(); f.StartupOff = o.Count; f.StartupNames = o.Select(i => i.Name).Distinct().ToList();
                });
            return Checkup.Judge(f).Select(x => new Row { Title = x.Title, Sub = x.Detail, C1 = x.Level == Level.First ? "Do first" : x.Level == Level.Worth ? "Worth doing" : "Good", S1 = -(int)x.Level, C2 = x.Gain, Tag = x }).ToList();
        }
        void OpenFinding()
        {
            var f = Sel<Finding>(); if (f == null) return;
            if (f.Page.Length > 0) Select(f.Page); else status.Text = f.Level == Level.Good ? "Nothing to do here." : "Save your work, then choose Start, Power, Restart.";
        }
        static string AdviceText(StartAdvice a) { return a == StartAdvice.CheckFirst ? "Check first" : a == StartAdvice.CanTurnOff ? "Can turn off" : a == StartAdvice.KeepOn ? "Keep on" : "Your choice"; }
        void StartupDetails(StartupItem i)
        {
            MessageBox.Show(W, TrustText(i.Trust) + "\n" + string.Join("\n", i.Why.Select(x => "•  " + x)) + "\n\n" + i.Hint + (i.Keep.Length > 0 ? "\n" + i.Keep : "") + "\n\nStarts from: " + i.From + (i.NeedsAdmin ? " (changing it needs administrator)" : "") +
                "\nRunning now: " + (i.IsRunning ? "yes, using " + Disk.Text(i.Memory) : "no") + (i.Target.Length > 0 ? "\nFile: " + i.Target : ""), i.Name);
        }
        async Task SetStartup(List<Row> rows, bool on)
        {
            var l = rows.Select(r => (StartupItem)r.Tag).Where(i => i.On != on).ToList(); if (l.Count == 0) { status.Text = "Those are already " + (on ? "on." : "off."); return; }
            var keep = on ? new List<StartupItem>() : l.Where(i => i.Advice == StartAdvice.KeepOn).ToList();
            if (!Ask((on ? "Start these with Windows?" : "Stop these from starting with Windows?") + "\n\n" + Names_(l.Select(i => i.Name)) + (keep.Count > 0 ? "\n\nBest left on: " + string.Join(", ", keep.Select(i => i.Name)) + "." : "") + "\n\n" + (on ? "" : "They stay installed, and anything running now keeps running. ") + "You can change this back here at any time.")) return;
            Working(on ? "Turning on…" : "Turning off…"); var bad = new List<string>(); await Task.Run(() => { foreach (var i in l) { string e = Startup.Set(i, on); if (e.Length > 0) bad.Add(i.Name + ": " + e); } });
            pages["check"].Rows = null; Done(null); if (bad.Count > 0) MessageBox.Show(W, string.Join("\n\n", bad), "Uproot");
            await Show("start", true); status.Text = Plural(l.Count - bad.Count, "item") + (on ? " turned on." : " turned off. This applies the next time you sign in.");
        }

        // ---------- memory ----------
        static string TrustText(Trust t) { return t == Trust.Suspicious ? "Suspicious" : t == Trust.Unverified ? "Not verified" : t == Trust.Verified ? "Known publisher" : "Windows"; }
        void MemorySummary(Page p)
        {
            var m = Memory.State(); var l = p.Rows.Select(r => (Running)r.Tag).ToList(); int bad = l.Count(g => g.Trust == Trust.Suspicious); long used = m.Ram - m.RamFree, over = m.Limit - m.LimitFree - m.Ram;
            p.Blurb = Disk.Text(used) + " of " + Disk.Text(m.Ram) + " RAM is in use (" + used * 100 / m.Ram + "%). " +
                (over > 1L << 30 ? "Programs have reserved " + Disk.Text(over) + " more than your RAM holds, so Windows uses the drive instead, which is slower. " : "") +
                (bad > 0 ? bad + " looks suspicious and is listed first." : "Nothing looks suspicious, but this isn't a virus scan.");
            if (bad > 1) p.Blurb = p.Blurb.Replace(bad + " looks suspicious and is", bad + " look suspicious and are");
            if (cur == p) N<TextBlock>("Blurb").Text = p.Blurb;
        }
        void MemoryDetails(Running g)
        {
            MessageBox.Show(W, TrustText(g.Trust) + "\n" + string.Join("\n", g.Why.Select(x => "•  " + x)) + "\n\n" + (g.Keep.Length > 0 ? g.Keep : g.Hint) + "\n\n" +
                "Memory: " + Disk.Text(g.Total) + " in total, " + Disk.Text(g.Ram) + " of it in RAM. The rest is compressed or on the drive.\nProcesses: " + g.Procs.Count + (g.Startup ? "\nStarts with Windows. Use the Startup page to change that." : "") +
                (g.Script.Length > 0 ? "\nScript: " + g.Script : "") + (g.Path.Length > 0 ? "\nFile: " + g.Path : ""), g.Name);
        }
        async Task ScanFile(List<Row> rows)
        {
            var g = Sel<Running>(); if (g == null) return;
            // For a script, the script is what matters, not the signed program running it.
            string f = g.Script.Length > 0 && Path.IsPathRooted(g.Script) && File.Exists(g.Script) ? g.Script : g.Path;
            Working("Microsoft Defender is scanning " + Path.GetFileName(f) + "…"); var r = await Task.Run(() => Memory.Defender(f)); Done(r.Item2);
            if (r.Item1 == false) { MessageBox.Show(W, r.Item2 + "\n\n" + f, "Uproot", MessageBoxButton.OK, MessageBoxImage.Warning); Process.Start(new ProcessStartInfo("windowsdefender://threat") { UseShellExecute = true }); }
        }
        async Task CloseRunning(List<Row> rows)
        {
            var l = rows.Select(r => (Running)r.Tag).ToList(); var open = l.Where(g => g.Window).ToList(); var back = l.Where(g => !g.Window).ToList();
            string q = ""; Func<Running, string> line = g => g.Name + "  " + Disk.Text(g.Total);
            if (open.Count > 0) q += "Ask to close (they can still offer to save):\n" + Names_(open.Select(line)) + "\n\n";
            if (back.Count > 0) q += "End now, because they have no window. Anything they are doing stops:\n" + Names_(back.Select(line)) + "\n\n";
            if (!Ask(q + "Save your work first. Continue?")) return;
            long before = Memory.State().LimitFree; var bad = new List<string>(); var stuck = new List<Running>(); int ok = 0; Working("");
            foreach (var g in open) { status.Text = "Closing " + g.Name + "…"; if (await Task.Run(() => Memory.Close(g, 6000))) ok++; else stuck.Add(g); }
            if (stuck.Count > 0 && !Ask("Still running:\n" + Names_(stuck.Select(g => g.Name)) + "\n\nThey may be asking you to save, or may keep running in the background. End them now? Unsaved work in them will be lost.")) stuck.Clear();
            foreach (var g in back.Concat(stuck)) { status.Text = "Ending " + g.Name + "…"; string e = await Task.Run(() => Memory.End(g)); if (e.Length == 0) ok++; else bad.Add(g.Name + ": " + e); }
            await Task.Delay(700); long freed = Memory.State().LimitFree - before; Done(null);
            if (bad.Count > 0) MessageBox.Show(W, string.Join("\n\n", bad), "Uproot");
            await Show("mem", true); status.Text = Plural(ok, "program") + " closed" + (freed > 50L << 20 ? ", about " + Disk.Text(freed) + " of memory freed." : ".");
        }

        // ---------- attached files, storage helper, suggestions ----------
        async Task ShowFiles(Row row)
        {
            if (row == null) { status.Text = "Click a program first, then choose Show files."; return; }
            var a = (InstalledApp)row.Tag; Working("Finding everything attached to " + a.Name + "…"); int total = 0;
            var found = await Task.Run(() => { var x = Attached.List(a, Inventory.Load()); total = Attached.Total; return x; });
            long size = found.Where(x => x.Kind == Kind.Folder).Sum(x => x.Size);
            var rows = found.Select(x => new Row { Title = x.Display, C1 = Label(x.Kind), C2 = x.Why, C3 = Disk.Text(x.Size), S3 = x.Size, Tag = x }).ToList();
            var p = new Page { Key = "files", Title = a.Name, Noun = "item", Checks = false, Cols = new[] { "Location", "Type", "Why it's listed", "Size" }, W = new double[] { 110, 220, 76 }, Load = () => rows, Empty = "Nothing attached to this program was found.",
                Blurb = (size > 0 ? Disk.Text(size) + " in " + total.ToString("N0") + " files. " : "") + (total > Attached.MaxFiles ? "The " + Attached.MaxFiles + " largest files are listed. " : "") + "Folders matched only by name may belong to something else." };
            p.AddChip("All", r => true); p.AddChip("Folders", r => ((Leftover)r.Tag).Kind == Kind.Folder); p.AddChip("Files", r => ((Leftover)r.Tag).Kind == Kind.File);
            p.AddChip("Shortcuts", r => ((Leftover)r.Tag).Kind == Kind.Shortcut); p.AddChip("Registry and services", r => ((Leftover)r.Tag).Kind > Kind.Shortcut);
            p.Acts.Add(new Act("Back", r => { Select("apps"); return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Save list…", r => { var d = new Microsoft.Win32.SaveFileDialog { Filter = "Text file|*.txt", FileName = System.Text.RegularExpressions.Regex.Replace(a.Name, @"[^\w .-]", "_") + " files.txt" }; if (d.ShowDialog(W) == true) { File.WriteAllLines(d.FileName, rows.Select(x => x.C1 + "\t" + x.C3 + "\t" + x.Title)); status.Text = "List saved."; } return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Open location", r => { var x = Sel<Leftover>(); if (x != null) { if (x.Kind <= Kind.Shortcut) OpenPath(x.Path); else status.Text = "Only files and folders can be opened."; } return Task.FromResult(0); }, false, true));
            p.Acts.Add(new Act("Uninstall", r => Uninstall(new List<Row> { row }), true, true));
            pages["files"] = p; foreach (RadioButton r in N<StackPanel>("NavPanel").Children) r.IsChecked = false;
            Done(null); await Show("files");
        }
        void SpaceSummary(Page p)
        {
            var d = Storage.SystemDrive(); var i = p.Rows.Select(r => (StorageItem)r.Tag).ToList();
            p.Blurb = Disk.Text(d.AvailableFreeSpace) + " free of " + Disk.Text(d.TotalSize) + ". About " + Amount(i.Where(x => x.Group == StorageItem.Safe)) + " is safe to clear, and " + Amount(i.Where(x => x.Group == StorageItem.Review)) + " is worth a look. Nothing is ticked for you.";
            if (cur == p) N<TextBlock>("Blurb").Text = p.Blurb;
        }
        static string Amount(IEnumerable<StorageItem> l) { long s = l.Sum(x => x.Size); return s > 0 ? Disk.Text(s) : "nothing"; }
        async Task ClearSpace(List<Row> rows)
        {
            var l = rows.Select(r => (StorageItem)r.Tag).ToList(); var bin = l.Where(i => i.Action == Clean.UserFile).ToList(); var gone = l.Except(bin).ToList();
            string q = "";
            if (gone.Count > 0) q += "Delete permanently:\n" + Names_(gone.Select(i => i.Title + "  " + Disk.Text(i.Size))) + "\n\n";
            if (bin.Count > 0) q += "Move to the Recycle Bin (space is freed when you empty it):\n" + Names_(bin.Select(i => i.Title + "  " + Disk.Text(i.Size))) + "\n\n";
            if (!Ask(q + "Continue?")) return;
            long before = Storage.SystemDrive().AvailableFreeSpace; var bad = new List<string>(); int ok = 0;
            Working("");
            // The Recycle Bin goes first, so files recycled in this same step are never emptied with it.
            foreach (var i in l.OrderBy(i => i.Action == Clean.RecycleBin ? 0 : 1)) { status.Text = "Clearing " + i.Title + "…"; string e = await Task.Run(() => Storage.Run(i)); if (e.Length == 0) ok++; else bad.Add(i.Title + ": " + e); }
            long freed = Storage.SystemDrive().AvailableFreeSpace - before;
            HistoryItem.Add(new HistoryItem { Name = "Free up space", Version = string.Join(", ", l.Select(i => i.Title)), When = DateTime.Now, Result = bad.Count == 0 ? "Cleared" : "Partly cleared", Items = ok, Freed = Math.Max(0, freed) });
            pages["hist"].Rows = null; Done(null); if (bad.Count > 0) MessageBox.Show(W, string.Join("\n\n", bad), "Uproot");
            await Show("space", true); status.Text = Plural(ok, "item") + " cleared" + (freed > 0 ? ", " + Disk.Text(freed) + " freed." : ".");
        }
        Row GetRow(Suggestion s) { return new Row { Title = s.Name, Sub = s.Why, C1 = s.Category, C2 = s.ForYou ? "Suggested" : "", Tag = s, OnCheck = () => { if (!batchCheck) Count(); } }; }
        async Task SearchApps(List<Row> rows)
        {
            string q = search.Text.Trim(); var p = pages["get"]; if (q.Length < 2) { search.Focus(); status.Text = "Type an app name in Search first."; return; }
            if (p.Rows == null) return;
            Working("Searching winget for " + q + "…"); var found = await Task.Run(() => Catalog.Search(q));
            p.Rows.RemoveAll(r => r.C1 == "Search result"); var have = new HashSet<string>(p.Rows.Select(r => ((Suggestion)r.Tag).Id), StringComparer.OrdinalIgnoreCase);
            p.Rows.AddRange(found.Where(s => !have.Contains(s.Id)).Select(GetRow)); p.Chip = 1; Done(null); await Show("get"); search.Text = q;
            if (found.Count == 0) status.Text = "winget found nothing for " + q + ".";
        }
        async Task InstallApps(List<Row> rows)
        {
            var l = rows.Select(r => (Suggestion)r.Tag).ToList();
            if (!Ask("Download and install " + Plural(l.Count, "app") + " with winget?\n\n" + Names_(l.Select(s => s.Name + "  (" + s.Id + ")")) + "\n\nThis accepts the licence terms of these apps and of the winget source. Windows may ask for permission.")) return;
            var bad = new List<string>(); Working("");
            foreach (var s in l) { status.Text = "Installing " + s.Name + "…"; string e = await Task.Run(() => Catalog.Install(s)); if (e.Length > 0) bad.Add(s.Name + ": " + e); }
            Done(null); if (bad.Count > 0) MessageBox.Show(W, string.Join("\n\n", bad), "Uproot");
            pages["apps"].Rows = null; await Show("get", true); status.Text = Plural(l.Count - bad.Count, "app") + " installed.";
        }

        // ---------- other tools ----------
        async Task RemoveStore(List<Row> rows)
        {
            var l = rows.Select(r => (StoreApp)r.Tag).ToList();
            if (!Ask("Remove " + Plural(l.Count, "app") + " for your account? Their local data is deleted too.\n\n" + Names_(l.Select(a => a.Name)))) return;
            var bad = new List<string>(); Working("");
            foreach (var a in l) { status.Text = "Removing " + a.Name + "…"; string e = await Task.Run(() => StoreApps.Remove(a)); if (e.Length > 0) bad.Add(a.Name + ": " + e); HistoryItem.Add(new HistoryItem { Name = a.Name, Version = a.Version, When = DateTime.Now, Result = e.Length == 0 ? "Uninstalled" : "Failed" }); }
            pages["hist"].Rows = null; Done(null); if (bad.Count > 0) MessageBox.Show(W, string.Join("\n\n", bad), "Uproot");
            await Show("store", true); status.Text = Plural(l.Count - bad.Count, "app") + " removed.";
        }
        Task RemoveExt(List<Row> rows)
        {
            var e = Sel<Extension>(); if (e == null) return Task.FromResult(0);
            string scheme = e.Browser == "Edge" ? "edge" : e.Browser == "Brave" ? "brave" : e.Browser == "Vivaldi" ? "vivaldi" : "chrome";
            string url = e.Browser == "Firefox" ? "about:addons" : scheme + "://extensions/?id=" + e.Id;
            Clipboard.SetText(url);
            Process.Start(new ProcessStartInfo(e.Exe, e.Browser == "Firefox" ? "-profile \"" + e.ProfileDir + "\"" : "--profile-directory=\"" + e.ProfileDir + "\" about:blank") { UseShellExecute = true });
            status.Text = "Paste into the address bar (Ctrl+V), press Enter, then choose Remove. The address is copied: " + url;
            return Task.FromResult(0);
        }
        async Task DoUpdates(List<Row> rows)
        {
            var l = rows.Select(r => (Update)r.Tag).ToList();
            if (!Ask("Download and install " + Plural(l.Count, "update") + " with winget?\n\n" + Names_(l.Select(u => u.Name + "  " + u.Current + " → " + u.Latest)) + "\n\nThis accepts the licence terms of these programs and of the winget source. Windows may ask for permission.")) return;
            var bad = new List<string>(); Working("");
            for (int i = 0; i < l.Count; i++) { var u = l[i]; status.Text = "Updating " + u.Name + " (" + (i + 1) + " of " + l.Count + ")…"; string e = await Task.Run(() => Updates.Install(u)); if (e.Length > 0) bad.Add(u.Name + ": " + e); }
            Done(null); if (bad.Count > 0) MessageBox.Show(W, string.Join("\n\n", bad), "Uproot");
            pages["apps"].Rows = null; await Show("upd", true); status.Text = Plural(l.Count - bad.Count, "update") + " installed.";
        }
        async Task MonStart() { Working("Recording the current state…"); monitorName = "Unnamed install"; var s = await Task.Run(() => Snapshot.Take()); monitorStart = s; Done("Monitoring. Install the program now, then choose Finish."); MonLabel(); }
        async Task MonFinish()
        {
            Working("Comparing…"); var before = monitorStart; string n = monitorName;
            var m = await Task.Run(() => { var x = before.Compare(Snapshot.Take(), n); if (x.Added.Count + x.Programs.Count > 0) x.Save(); return x; });
            monitorStart = null; pages["apps"].Rows = null; Done(null); await Show("mon", true); MonLabel();
            status.Text = m.Added.Count + m.Programs.Count == 0 ? "No changes found, so nothing was saved." : "Recorded " + m.Name + ".";
        }
        void MonLabel() { if (cur != null && cur.Key == "mon" && actions.Children.Count > 0) ((Button)actions.Children[actions.Children.Count - 1]).Content = monitorStart == null ? "Start" : "Finish"; }

        void AddShred(Page p, string path)
        {
            if (!Guard.SafePath(path)) { MessageBox.Show(W, "That location is protected:\n" + path, "Uproot"); return; }
            if (p.Rows == null || p.Rows.Any(r => (string)r.Tag == path)) return;
            long s = Disk.Size(path); p.Rows.Add(new Row { Title = Path.GetFileName(path), Sub = path, C1 = Directory.Exists(path) ? "Folder" : "File", C2 = Disk.Text(s), S2 = s, Tag = path, Checked = true, OnCheck = Count }); Filter();
        }
        async Task Shred(List<Row> rows)
        {
            if (!Ask("Permanently destroy " + Plural(rows.Count, "item") + "? This can't be undone, and nothing goes to the Recycle Bin.\n\n" + Names_(rows.Select(r => (string)r.Tag)))) return;
            Working("Shredding…"); var bad = new List<string>();
            foreach (var r in rows) { string f = (string)r.Tag; status.Text = "Shredding " + r.Title + "…"; string e = await Task.Run(() => Shredder.Shred(f)); if (e.Length == 0) pages["shred"].Rows.Remove(r); else bad.Add(r.Title + ": " + e); }
            busy = false; bar.Visibility = Visibility.Collapsed; Filter(); status.Text = Plural(rows.Count - bad.Count, "item") + " shredded.";
            if (bad.Count > 0) MessageBox.Show(W, string.Join("\n", bad), "Uproot");
        }
        async Task RestoreReg(List<Row> rows)
        {
            var h = Sel<HistoryItem>(); if (h == null) return;
            string folder = h.Backup.Length > 0 ? Path.Combine(Paths.Backups, Path.GetFileName(h.Backup)) : "";      // by name, so it still works after the app is moved
            var files = folder.Length > 0 && Directory.Exists(folder) ? Directory.GetFiles(folder, "*.reg") : new string[0];
            if (files.Length == 0) { status.Text = "This entry has no registry backup."; return; }
            if (!Ask("Put back " + Plural(files.Length, "registry item") + " removed for " + h.Name + "?")) return;
            Working("Restoring…"); int ok = await Task.Run(() => files.Count(f => Cmd.Run("reg.exe", "import \"" + f + "\" /reg:64", 60000).Item1 == 0));
            Done(ok + " of " + files.Length + " restored." + (ok < files.Length && !Uninstaller.IsAdmin ? " The rest need administrator." : ""));
        }

        void HookTarget()
        {
            if (cur == null || cur.Key != "force" || actions.Children.Count == 0) return;
            var b = (Button)actions.Children[actions.Children.Count - 1]; if (b.Cursor == Cursors.Cross) return; b.Cursor = Cursors.Cross; bool drag = false;
            b.PreviewMouseLeftButtonDown += (s, e) => { drag = true; Mouse.Capture(b); Mouse.OverrideCursor = Cursors.Cross; W.Opacity = 0.35; e.Handled = true; };
            b.LostMouseCapture += (s, e) => { drag = false; W.Opacity = 1; Mouse.OverrideCursor = null; };
            b.PreviewMouseLeftButtonUp += async (s, e) =>
            {
                if (!drag) return; e.Handled = true; Native.POINT pt; Native.GetCursorPos(out pt); IntPtr hw = Native.WindowFromPoint(pt); int pid; Native.GetWindowThreadProcessId(hw, out pid); Mouse.Capture(null);
                if (pid == Process.GetCurrentProcess().Id) { status.Text = "Let go over another program's window."; return; }
                string exe = Native.ExePath(pid);
                if (exe.Length == 0) { status.Text = "That program is protected. Restart Uproot as administrator and try again."; return; }
                if (exe.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0 || exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) { Select("store"); return; }
                await ForcePath(Path.GetDirectoryName(exe));
            };
        }

        // ---------- developer preview: Uproot.exe --shot <folder> [page key] ----------
        public async Task Shoot(string dir, string only)
        {
            Directory.CreateDirectory(dir);
            var sample = (await Task.Run(() => Inventory.Load())).First(a => a.Location.Length > 0);
            await Review(new List<InstalledApp> { sample }, false);       // only lists; nothing is removed without the button
            await ShowFiles(new Row { Tag = sample });
            foreach (var p in pages.Values.Reverse().Where(x => only == null || x.Key == only).ToList())
            {
                if (p.Nav != null) Select(p.Key); else await Show(p.Key); for (int i = 0; i < 900 && (p.Rows == null && empty.Text == p.Loading || i < 8); i++) await Task.Delay(100);
                await Task.Delay(p.Key == "apps" ? 2500 : 300);
                var root = (FrameworkElement)W.Content; var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                var dv = new DrawingVisual(); using (var c = dv.RenderOpen()) { c.DrawRectangle(W.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight)); c.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight)); }
                bmp.Render(dv); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp)); using (var f = File.Create(Path.Combine(dir, p.Key + ".png"))) enc.Save(f);
            }
            W.Close();
        }
    }

    static class Icons
    {
        public static ImageSource For(InstalledApp a)
        {
            string f = Guard.Norm(Cmd.IconFile(a.IconSpec)); int i = 0; var m = System.Text.RegularExpressions.Regex.Match(a.IconSpec, @",\s*(-?\d+)$"); if (m.Success) int.TryParse(m.Groups[1].Value, out i);
            if (f.Length > 0 && File.Exists(f)) return FromFile(f, i);
            try { if (a.Location.Length > 0 && Directory.Exists(a.Location)) { string e = Directory.GetFiles(a.Location, "*.exe").FirstOrDefault(x => !Path.GetFileName(x).StartsWith("unins", StringComparison.OrdinalIgnoreCase)); if (e != null) return FromFile(e, 0); } } catch (Exception) { }
            return null;
        }
        public static ImageSource FromFile(string f, int idx)
        {
            var h = new IntPtr[1];
            if (Native.ExtractIconExW(f, idx, h, null, 1) == 0 || h[0] == IntPtr.Zero) return null;
            try { var s = Imaging.CreateBitmapSourceFromHIcon(h[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); s.Freeze(); return s; }
            catch (Exception) { return null; } finally { Native.DestroyIcon(h[0]); }
        }
    }

    public static class Entry
    {
        [STAThread] public static void Main(string[] args)
        {
            var app = new Application(); app.DispatcherUnhandledException += (s, e) => { MessageBox.Show(e.Exception.Message, "Uproot"); e.Handled = true; };
            var sh = new Shell();
            if (args.Length >= 2 && args[0] == "--shot") { sh.W.WindowStartupLocation = WindowStartupLocation.Manual; sh.W.Left = -20000; sh.W.Top = 0; sh.W.ShowInTaskbar = false; sh.W.ShowActivated = false; }      // out of the way of whoever is using the PC
            sh.W.Loaded += async (s, e) => { if (args.Length >= 2 && args[0] == "--shot") await sh.Shoot(args[1], args.Length > 2 ? args[2] : null); else sh.Select("apps"); };
            app.Run(sh.W);
        }
    }
}
