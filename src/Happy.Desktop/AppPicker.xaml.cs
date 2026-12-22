using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Happy.Desktop;

public partial class AppPicker : UserControl
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    readonly Dictionary<string, Choice> entries = new(CI);
    readonly List<string> selected = [];
    readonly HashSet<string> inspected = new(CI);
    readonly Dictionary<string, (string Name, bool Custom)> saved = new(CI);
    readonly Policy policy;
    readonly string? editing,
        editingSid;
    readonly Window owner;
    CancellationTokenSource scan = new();
    bool loading,
        started;
    int relatedCount;

    internal string? RuleSid
    {
        get;
        set
        {
            if (CI.Equals(field, value))
                return;
            field = value;
            ReadRules();
            foreach (var choice in entries.Values)
                choice.SetRoute(saved.GetValueOrDefault(choice.Entry.File));
            UpdateSelection();
        }
    }

    void ReadRules()
    {
        saved.Clear();
        foreach (var r in policy.Rules.Where(r => r.Type == "App" && CI.Equals(r.UserSid, RuleSid)))
            saved[r.Match] = (RouteLabel(policy, r.Via), policy.Names.ContainsKey(r.Via));
    }

    internal AppPicker(
        Window owner,
        Policy policy,
        string? initial = null,
        string? editingSid = null
    )
    {
        InitializeComponent();
        this.owner = owner;
        this.policy = policy;
        editing = initial;
        this.editingSid = editingSid;
        if (editingSid == null)
            ReadRules();
        else
            RuleSid = editingSid;
        if (!string.IsNullOrWhiteSpace(initial))
        {
            selected.Add(initial);
            entries[initial] = new(
                AppEntry.Manual(initial),
                true,
                saved.GetValueOrDefault(initial)
            );
        }
        InstallationScope.ItemsSource = AppScope
            .Options.Select(scope => new
            {
                Scope = scope,
                Label = ScopeLabel(scope),
                Inset = new Thickness(
                    BorderMetrics.NestedOffset(BorderMetrics.ScopeDepth(scope)),
                    0,
                    0,
                    0
                ),
                Font = scope == AppScope.All
                || scope == AppScope.Global
                || scope == AppScope.Unknown
                    ? AppFonts.Body
                    : AppFonts.UserText,
            })
            .ToArray();
        InstallationScope.SelectedIndex = 0;
        Filter.SelectedIndex = 0;
        UpdateSelection();
        owner.ContentRendered += (_, _) =>
        {
            if (IsVisible)
                Search.Focus();
        };
        owner.Closed += (_, _) =>
        {
            scan.Cancel();
            scan.Dispose();
        };
    }

    internal void Activate()
    {
        if (!started)
        {
            started = true;
            Reload();
        }
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible)
                (Manual.Visibility == Visibility.Visible ? FileName : Search).Focus();
        });
    }

    void Rescan(object sender, RoutedEventArgs e) => Reload();

    async void Reload()
    {
        scan.Cancel();
        scan.Dispose();
        scan = new();
        CancellationToken token = scan.Token;
        loading = true;
        Refresh.IsEnabled = false;
        entries.Clear();
        inspected.Clear();
        foreach (var path in selected)
            entries[path] = new(AppEntry.Manual(path), true, saved.GetValueOrDefault(path));
        ShowResults();
        try
        {
            var progress = new Progress<List<AppEntry>>(items =>
            {
                if (!token.IsCancellationRequested && loading)
                    Merge(items);
            });
            var found = await AppCatalog.Load(
                policy
                    .Rules.Where(r => r.Type == "App")
                    .Select(r => r.Match)
                    .Where(Path.IsPathFullyQualified)
                    .Distinct(CI)
                    .ToArray(),
                token,
                progress
            );
            if (token.IsCancellationRequested)
                return;
            Merge(found);
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!token.IsCancellationRequested)
                Alert(Tr("Some apps could not be read. Try Refresh or use Advanced."));
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                loading = false;
                Refresh.IsEnabled = true;
                foreach (var file in selected.ToArray())
                    Inspect(entries[file].Entry);
                UpdateSelection();
                ShowResults();
            }
        }
    }

    void Merge(IEnumerable<AppEntry> found)
    {
        foreach (var entry in found)
        {
            if (entries.TryGetValue(entry.File, out var prev) && prev.Entry == entry)
                continue;
            entries[entry.File] = new(
                entry,
                selected.Contains(entry.File, CI),
                saved.GetValueOrDefault(entry.File)
            );
        }
        UpdateSelection();
        ShowResults();
    }

    async void Inspect(AppEntry entry)
    {
        if (loading || !inspected.Add(entry.File))
            return;
        var token = scan.Token;
        var nearby = await Task.Run(() => AppCatalog.Siblings(entry, token));
        if (token.IsCancellationRequested)
            return;
        bool changed = false;
        foreach (var item in nearby)
            changed |= entries.TryAdd(
                item.File,
                new(item, false, saved.GetValueOrDefault(item.File))
            );
        if (changed)
        {
            UpdateSelection();
            ShowResults();
        }
    }

    bool InScope(Choice choice) =>
        (InstallationScope.SelectedValue as AppScope ?? AppScope.All).Includes(choice.Scope);

    bool IsRelated(Choice choice) =>
        !choice.Picked && selected.Any(x => AppCatalog.Related(entries[x].Entry, choice.Entry));

    void ShowResults(bool fromTop = false)
    {
        if (Results == null)
            return;
        var scoped = entries.Values.Where(InScope);
        var pool = Filter.SelectedIndex switch
        {
            1 => scoped.Where(c => c.Entry.Running),
            2 => scoped.Where(IsRelated),
            3 => scoped.Where(c => c.Picked),
            _ => scoped,
        };
        var choices = AppEntry
            .Search(pool.Select(c => c.Entry), Search.Text)
            .Select(x => entries[x.File])
            .ToArray();
        // Only the view moves when a box is checked. Keep the catalog ranking within
        // each group and preserve the order of the paths returned by Matches().
        for (int i = 0; i < choices.Length; i++)
            choices[i].SearchRank = i;
        if (fromTop)
            Results.SelectedIndex = -1;
        var prior = Results.SelectedItem as Choice;
        var view = new ListCollectionView(choices);
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Add(new(nameof(Choice.Picked), ListSortDirection.Descending));
            view.SortDescriptions.Add(new(nameof(Choice.SearchRank), ListSortDirection.Ascending));
            view.IsLiveSorting = true;
        }
        Results.ItemsSource = view;
        if (choices.Length > 0)
        {
            if (prior != null && choices.Contains(prior))
                Results.SelectedItem = prior;
            else if (Search.Text.Length > 0)
                Results.SelectedIndex = 0;
            if (fromTop)
                Results.ScrollIntoView(Results.Items[0]);
        }
        Empty.Text =
            choices.Length > 0 ? ""
            : loading ? Tr("Finding applications…")
            : Filter.SelectedIndex switch
            {
                2 when selected.Count == 0 => Tr("Select an app first to find related files."),
                2 => Tr(
                    "No other related files found here.\nTry Running or add another .exe in Advanced."
                ),
                3 => Tr("No selected files match this view."),
                _ => Tr("No matches. Open the app and refresh,\nor choose an .exe in Advanced."),
            };
        UpdateCount();
    }

    void UpdateCount()
    {
        int n = Results.Items.Count;
        Count.Text =
            (loading ? Tr("Finding apps…   ·   ") : "")
            + n
            + (
                Ru ? Plural(n, " результат", " результата", " результатов")
                : n == 1 ? " result"
                : " results"
            )
            + "   ·   "
            + SelectedCount(selected.Count);
    }

    void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Results == null)
            return;
        UpdateSelection();
        ShowResults(fromTop: true);
    }

    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (Results == null)
            return;
        bool typed = Search.Text.Length > 0;
        Hint.Visibility = typed ? Visibility.Collapsed : Visibility.Visible;
        ResetSearch.Visibility = typed ? Visibility.Visible : Visibility.Collapsed;
        ShowResults(fromTop: true);
    }

    void ClearSearch(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Search.Focus();
    }

    void ShowRelated(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Filter.SelectedIndex = Filter.SelectedIndex == 2 ? 0 : 2;
        Search.Focus();
    }

    void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Search.Text.Length > 0)
        {
            Search.Clear();
            e.Handled = true;
            return;
        }
        if (Results.Items.Count == 0)
            return;
        if (e.Key == Key.Down || e.Key == Key.Up)
        {
            int idx = Results.SelectedIndex;
            Results.SelectedIndex = Math.Clamp(
                idx + (e.Key == Key.Down ? 1 : -1),
                0,
                Results.Items.Count - 1
            );
            Results.ScrollIntoView(Results.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Results.SelectedItem is Choice choice)
        {
            Toggle(choice);
            Search.SelectAll();
            e.Handled = true;
        }
    }

    void ResultKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && Results.SelectedItem is Choice item)
        {
            Toggle(item);
            e.Handled = true;
        }
    }

    void SelectRow(object sender, RoutedEventArgs e)
    {
        if (((CheckBox)sender).DataContext is Choice choice)
            Toggle(choice);
    }

    void Toggle(Choice choice)
    {
        if (choice.Picked)
        {
            selected.RemoveAll(path => CI.Equals(path, choice.Entry.File));
            choice.Picked = false;
        }
        else
        {
            selected.Add(choice.Entry.File);
            choice.Picked = true;
            Inspect(choice.Entry);
        }
        UpdateSelection();
        if (Filter.SelectedIndex >= 2)
            ShowResults();
        else
            UpdateCount();
    }

    void UpdateSelection()
    {
        PickedFiles.Children.Clear();
        bool anyShared = false;
        foreach (string file in selected)
        {
            var item = entries[file];
            var button = new Button
            {
                Content = new TextBlock
                {
                    Text = item.Entry.Exe + "   ×",
                    FontFamily = AppFonts.Technical,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                Style = (Style)FindResource("ActionLink"),
                MaxWidth = 244,
                Padding = new Thickness(10, 4, 10, 4),
                MinHeight = 28,
                Background = (System.Windows.Media.Brush)FindResource("Hover"),
                ToolTip = Tr("Remove from selection\n") + file,
                Margin = new Thickness(0, 2, 6, 3),
            };
            AutomationProperties.SetName(
                button,
                Ru ? $"Убрать {file} из выбранных" : "Remove " + file + " from selection"
            );
            button.Click += (_, _) => Toggle(entries[file]);
            PickedFiles.Children.Add(button);
            anyShared |= item.Entry.Shared;
        }
        PickedArea.Visibility = selected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        relatedCount = entries.Values.Where(InScope).Count(IsRelated);
        bool related = Filter.SelectedIndex == 2;
        SeeRelated.Visibility =
            relatedCount > 0 || related ? Visibility.Visible : Visibility.Collapsed;
        SeeRelated.Content = related
            ? Tr("←  All apps")
            : Tr("Related files  ·  ") + relatedCount + "  →";
        Help.FontFamily = selected.Count == 1 && !related ? AppFonts.Technical : AppFonts.Body;
        Help.Text = related
            ? Tr(
                "Suggestions use nearby files and product information. Choose only the helpers you want."
            )
            : selected.Count switch
            {
                0 => "",
                1 => selected[0],
                _ => Ru
                    ? $"Отдельных правил: {selected.Count}. Наведите курсор на файл, чтобы увидеть полный путь."
                    : selected.Count + " separate rules. Hover over a file to see its full path.",
            };
        Help.Visibility = Help.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var existing = selected.FirstOrDefault(file =>
            !(CI.Equals(file, editing) && CI.Equals(editingSid, RuleSid)) && saved.ContainsKey(file)
        );
        Alert(
            existing != null
                ? Path.GetFileName(existing)
                    + Tr(" already has a rule for ")
                    + saved[existing].Name
                    + Tr(". Edit that rule or remove the file from this selection.")
            : anyShared
                ? Tr(
                    "This selection includes a shared program. Its rule can affect other apps that use it."
                )
            : ""
        );
    }

    void Alert(string text)
    {
        Warning.Text = text;
        Warning.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void ToggleAdvanced(object sender, RoutedEventArgs e)
    {
        bool advanced = Manual.Visibility != Visibility.Visible;
        if (!advanced && !CommitText())
            return;
        Discover.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        Manual.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        Motion.Reveal(advanced ? Manual : Discover);
        Advanced.Content = advanced ? Tr("←  Search apps") : Tr("Advanced  ·  .exe");
        (advanced ? FileName : Search).Focus();
    }

    void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Tr("Choose applications"),
            Filter = Tr("Windows applications|*.exe"),
            Multiselect = true,
        };
        if (dialog.ShowDialog(owner) != true)
            return;
        foreach (var path in dialog.FileNames)
            AddPath(path);
    }

    void FileKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitText();
            e.Handled = true;
        }
    }

    void AddTyped(object sender, RoutedEventArgs e) => CommitText();

    void AddPath(string path)
    {
        if (!entries.TryGetValue(path, out var item))
            entries[path] = item = new(AppEntry.Manual(path), false, saved.GetValueOrDefault(path));
        if (!item.Picked)
            Toggle(item);
        ShowResults();
    }

    bool CommitText()
    {
        if (string.IsNullOrWhiteSpace(FileName.Text))
            return true;
        try
        {
            var path = new Rule("App", FileName.Text.Trim().Trim('"'), "Block").Clean().Match;
            AddPath(path);
            FileName.Clear();
            return true;
        }
        catch (Exception ex)
        {
            Alert(Problem(ex.Message));
            return false;
        }
    }

    internal string[] Matches()
    {
        if (!CommitText())
            throw new Exception(Tr("Correct the executable name or path."));
        if (selected.Count == 0)
            throw new Exception(Tr("Select an application first."));
        return selected.ToArray();
    }

    // Only visible rows request icons. Read resources without launching the program.
    sealed class Choice(AppEntry entry, bool picked, (string? Name, bool Custom) route = default)
        : INotifyPropertyChanged
    {
        public AppEntry Entry => entry;
        public AppScope Scope { get; } = AppScope.For(entry.File);

        public override string ToString() => Entry.Description;

        public int SearchRank { get; set; }
        public string Detail =>
            Entry.Folder.Length == 0 ? Entry.Exe + Tr("  ·  All locations") : Entry.Detail;
        public string Status => route.Name == null ? Tr(Entry.Badge) : Tr("Rule · ");
        public string Route => route.Name ?? "";
        public FontFamily RouteFont => route.Custom ? AppFonts.UserText : AppFonts.Body;

        public void SetRoute((string? Name, bool Custom) value)
        {
            if (route == value)
                return;
            route = value;
            PropertyChanged?.Invoke(this, new(nameof(Status)));
            PropertyChanged?.Invoke(this, new(nameof(Route)));
            PropertyChanged?.Invoke(this, new(nameof(RouteFont)));
        }

        bool chosen = picked;
        public bool Picked
        {
            get => chosen;
            set
            {
                chosen = value;
                PropertyChanged?.Invoke(this, new(nameof(Picked)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        bool requested;
        BitmapSource? icon;
        public bool HasIcon => icon != null;
        public BitmapSource? Icon
        {
            get
            {
                if (!requested)
                {
                    requested = true;
                    LoadIcon();
                }
                return icon;
            }
        }

        static readonly SemaphoreSlim slots = new(3);

        async void LoadIcon()
        {
            if (!AppCatalog.Local(Entry.File))
                return;
            await slots.WaitAsync();
            try
            {
                icon = await Task.Run(() => ReadIcon(Entry.File));
                if (icon != null)
                {
                    PropertyChanged?.Invoke(this, new(nameof(Icon)));
                    PropertyChanged?.Invoke(this, new(nameof(HasIcon)));
                }
            }
            catch { }
            finally
            {
                slots.Release();
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconEx(
            string path,
            int index,
            out IntPtr large,
            IntPtr small,
            uint count
        );

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr icon);

        static BitmapSource? ReadIcon(string path)
        {
            ExtractIconEx(path, 0, out var handle, IntPtr.Zero, 1);
            if (handle == IntPtr.Zero)
                return null;
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(
                    handle,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions()
                );
                image.Freeze();
                return image;
            }
            finally
            {
                DestroyIcon(handle);
            }
        }
    }
}
