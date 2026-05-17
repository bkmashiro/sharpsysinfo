using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SysInfoHelper.Models;
using SysInfoHelper.Providers;

namespace SysInfoHelper;

public partial class MainWindow : Window
{
    private readonly SensorProvider _sensors = new();
    private readonly ObservableCollection<SensorReading> _sensorRows = new();
    private readonly Dictionary<string, SensorReading> _sensorIndex = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private SystemReport? _report;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += (_, _) => { _timer.Stop(); _sensors.Dispose(); };
        _timer.Tick += async (_, _) => await PollSensorsAsync();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await CollectAsync(initial: true);
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await CollectAsync(initial: false);

    private async Task CollectAsync(bool initial)
    {
        RefreshBtn.IsEnabled = false;
        StatusLbl.Text = "Collecting system information…";
        _timer.Stop();

        var report = await Task.Run(() =>
        {
            _sensors.EnsureOpen();
            return ReportBuilder.Build(_sensors);
        });

        _report = report;
        BuildTabs(report);

        _timer.Start();
        RefreshBtn.IsEnabled = true;
        var sensErr = _sensors.OpenError;
        StatusLbl.Text = $"Updated {DateTime.Now:HH:mm:ss}  •  " +
            $"{report.Sections.Count} sections, {report.Disks.Count} disk(s), {report.Sensors.Count} sensors" +
            (sensErr is null ? "" : $"  •  sensor init: {sensErr}");
    }

    private void BuildTabs(SystemReport r)
    {
        int selected = Tabs.SelectedIndex;
        Tabs.Items.Clear();

        Tabs.Items.Add(Tab("Summary", BuildSummary(r)));
        foreach (var sec in r.Sections)
            Tabs.Items.Add(Tab(sec.Name, BuildSection(sec)));
        Tabs.Items.Add(Tab($"Storage ({r.Disks.Count})", BuildStorage(r)));
        Tabs.Items.Add(Tab($"Sensors ({r.Sensors.Count})", BuildSensors(r)));

        Tabs.SelectedIndex = selected >= 0 && selected < Tabs.Items.Count ? selected : 0;
    }

    private static TabItem Tab(string header, UIElement content) => new()
    {
        Header = header,
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12),
            Content = content,
        },
    };

    // ---- builders ---------------------------------------------------------

    private static UIElement BuildSummary(SystemReport r)
    {
        var panel = new StackPanel();
        InfoItem? Find(string sec, string label) =>
            r.Sections.FirstOrDefault(s => s.Name == sec)?
                .Items.FirstOrDefault(i => i.Label == label);

        var rows = new List<InfoItem>();
        void Take(string sec, string label, string? asLabel = null)
        {
            var v = Find(sec, label);
            if (v is not null) rows.Add(new InfoItem(asLabel ?? $"{sec} — {label}", v.Value));
        }

        var cpu = r.Sections.FirstOrDefault(s => s.Name == "CPU");
        rows.Add(new InfoItem("CPU", cpu?.Items.FirstOrDefault(i => i.Label == "Brand string")?.Value ?? "—"));
        Take("Memory", "Total physical", "Installed RAM");
        Take("Operating System", "Caption", "OS");
        Take("Operating System", "Build number", "OS build");
        Take("Motherboard", "Product", "Motherboard");
        var gpu = r.Sections.FirstOrDefault(s => s.Name == "GPU");
        if (gpu?.Groups.Count > 0) rows.Add(new InfoItem("GPU", gpu.Groups[0].Title.Replace("Adapter 1: ", "")));
        rows.Add(new InfoItem("Disks", string.Join(" • ", r.Disks.Select(d => $"{d.Model} ({d.Size}) {d.Temperature}"))));
        Take("Operating System", "Elevated", "Running as admin");

        panel.Children.Add(Header("System summary"));
        panel.Children.Add(KvGrid(rows));
        return panel;
    }

    private static UIElement BuildSection(InfoSection sec)
    {
        var panel = new StackPanel();
        if (sec.Items.Count > 0)
        {
            panel.Children.Add(Header(sec.Name));
            panel.Children.Add(KvGrid(sec.Items));
        }
        foreach (var g in sec.Groups)
        {
            panel.Children.Add(Header(g.Title));
            panel.Children.Add(KvGrid(g.Items));
        }
        if (sec.Items.Count == 0 && sec.Groups.Count == 0)
            panel.Children.Add(new TextBlock { Text = "No data.", Margin = new Thickness(4) });
        return panel;
    }

    private static UIElement BuildStorage(SystemReport r)
    {
        var panel = new StackPanel();
        if (r.Disks.Count == 0)
            panel.Children.Add(new TextBlock { Text = "No physical disks reported." });

        foreach (var d in r.Disks)
        {
            panel.Children.Add(Header($"{d.Name}"));
            var ident = new List<InfoItem>
            {
                new("Model", d.Model),
                new("Firmware", d.Firmware),
                new("Serial", d.Serial),
                new("Interface", d.BusType),
                new("Media", d.MediaType),
                new("Capacity", d.Size),
                new("Health", d.Health),
                new("Temperature", d.Temperature),
            };
            ident.AddRange(d.Extra);
            panel.Children.Add(KvGrid(ident));

            if (d.Volumes.Count > 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "Volumes & partitions",
                    Foreground = (Brush)new BrushConverter().ConvertFromString("#A6ADC8")!,
                    Margin = new Thickness(2, 8, 0, 4),
                });
                panel.Children.Add(KvGrid(d.Volumes));
            }

            if (d.Smart.Count > 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "S.M.A.R.T. attributes",
                    Foreground = (Brush)new BrushConverter().ConvertFromString("#A6ADC8")!,
                    Margin = new Thickness(2, 8, 0, 4),
                });
                var dg = NewGrid();
                AddCol(dg, "ID", "Id", 50);
                AddCol(dg, "Attribute", "Name", 240);
                AddCol(dg, "Current", "Current", 70);
                AddCol(dg, "Worst", "Worst", 70);
                AddCol(dg, "Threshold", "Threshold", 80);
                AddCol(dg, "Raw", "RawValue", 200);
                AddCol(dg, "Status", "Status", 150);
                dg.ItemsSource = d.Smart;
                panel.Children.Add(dg);
            }
        }
        return panel;
    }

    private UIElement BuildSensors(SystemReport r)
    {
        _sensorRows.Clear();
        _sensorIndex.Clear();
        foreach (var s in r.Sensors)
        {
            _sensorRows.Add(s);
            _sensorIndex[Key(s)] = s;
        }

        var view = new System.Windows.Data.CollectionViewSource { Source = _sensorRows };
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(SensorReading.Hardware)));
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(SensorReading.Hardware), System.ComponentModel.ListSortDirection.Ascending));
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(SensorReading.Kind), System.ComponentModel.ListSortDirection.Ascending));

        var dg = NewGrid();
        AddCol(dg, "Type", "Kind", 110);
        AddCol(dg, "Sensor", "Name", 320);
        AddCol(dg, "Value", "Value", 160);
        dg.ItemsSource = view.View;
        dg.GroupStyle.Add(GroupHeaderStyle());

        if (r.Sensors.Count == 0)
        {
            var p = new StackPanel();
            p.Children.Add(Header("Sensors"));
            p.Children.Add(new TextBlock
            {
                Text = _sensors.OpenError is { } err
                    ? $"LibreHardwareMonitor could not start: {err}\nRun the app as Administrator for full sensor access."
                    : "No sensors exposed by this hardware.",
                TextWrapping = TextWrapping.Wrap,
            });
            return p;
        }
        return dg;
    }

    private static GroupStyle GroupHeaderStyle()
    {
        var gs = new GroupStyle();
        var tpl = new DataTemplate();
        var factory = new System.Windows.FrameworkElementFactory(typeof(TextBlock));
        factory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        factory.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        factory.SetValue(TextBlock.ForegroundProperty,
            (Brush)new BrushConverter().ConvertFromString("#89DCEB")!);
        factory.SetValue(TextBlock.MarginProperty, new Thickness(2, 10, 0, 4));
        factory.SetValue(TextBlock.FontSizeProperty, 14.0);
        tpl.VisualTree = factory;
        gs.HeaderTemplate = tpl;
        return gs;
    }

    // ---- sensor polling ---------------------------------------------------

    private async Task PollSensorsAsync()
    {
        List<SensorReading> latest;
        try { latest = await Task.Run(() => _sensors.Poll()); }
        catch { return; }

        foreach (var s in latest)
        {
            if (_sensorIndex.TryGetValue(Key(s), out var existing))
                existing.Value = s.Value;
            else
            {
                _sensorIndex[Key(s)] = s;
                _sensorRows.Add(s);
            }
        }
    }

    private static string Key(SensorReading s) => $"{s.Hardware}|{s.Kind}|{s.Name}";

    // ---- export -----------------------------------------------------------

    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var dlg = new SaveFileDialog
        {
            FileName = $"sysinfo-{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            Filter = "Text report (*.txt)|*.txt",
        };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, ReportBuilder.ToPlainText(_report));
        StatusLbl.Text = $"Report written to {dlg.FileName}";
    }

    // ---- small UI helpers -------------------------------------------------

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontSize = 16,
        FontWeight = FontWeights.Bold,
        Foreground = (Brush)new BrushConverter().ConvertFromString("#89DCEB")!,
        Margin = new Thickness(2, 12, 0, 6),
    };

    private static DataGrid NewGrid() => new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserAddRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        Margin = new Thickness(0, 0, 0, 6),
        MaxWidth = 1000,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    private static void AddCol(DataGrid dg, string header, string path, double width) =>
        dg.Columns.Add(new DataGridTextColumn
        {
            Header = header,
            Binding = new System.Windows.Data.Binding(path),
            Width = width,
        });

    private static DataGrid KvGrid(IEnumerable<InfoItem> items)
    {
        var dg = NewGrid();
        AddCol(dg, "Property", nameof(InfoItem.Label), 260);
        AddCol(dg, "Value", nameof(InfoItem.Value), 700);
        dg.ItemsSource = items.ToList();
        return dg;
    }
}
