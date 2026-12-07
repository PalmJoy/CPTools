using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CPSystemMonitor.App;
using CPSystemMonitor.Core.Model;
using CPSystemMonitor.Core.Monitoring;
using CPSystemMonitor.Core.Storage;
using CPSystemMonitor.Platform;
using CPSystemMonitor.Platform.MacOS;
using CPSystemMonitor.Platform.Windows;
namespace CPSystemMonitor.Desktop.Tests;
public sealed class MonitorUiTests
{
    [AvaloniaFact] public void Monitor_explanations_only_describe_the_selected_operating_system()
    {
        string original = Loc.StartupLanguage;
        try
        {
            foreach (string language in new[] { "en", "ja" })
            {
                Loc.StartupLanguage = language;
                foreach (bool mac in new[] { false, true })
                {
                    string[] notes = [MonitorText.StorageScope(mac), MonitorText.MemoryScope(mac),
                        MonitorText.DetailedCollectionNote(mac), MonitorText.ProcessPermissionNote(mac)];
                    Assert.All(notes, note => Assert.DoesNotContain(mac ? "Windows" : "Mac", note, StringComparison.OrdinalIgnoreCase));
                    Assert.Contains(mac ? "nettop" : "ETW", MonitorText.DetailedCollectionNote(mac));
                }
            }
        }
        finally { Loc.StartupLanguage = original; }
    }
    [AvaloniaFact] public void Advanced_settings_permission_button_is_explicit_and_describes_the_session()
    {
        var (hub, root) = Hub();
        using IPlatformServices platform = OperatingSystem.IsMacOS() ? new MacPlatformServices() : new WindowsPlatformServices();
        int requests = 0;
        var window = new SettingsWindow(new(hub, platform, new(root, true), () => null, _ => { }, () => { },
            RequestProcessPermissions: () => requests++, ProcessPermissionStatus: () => "limited"));
        window.Show();
        try
        {
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            tabs.SelectedIndex = 7; Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, requests);
            var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => Equals(b.Content, "Request permissions…")).ToArray();
            Assert.NotEmpty(buttons);
            buttons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, requests);
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
            Assert.DoesNotContain(texts, s => s.Contains(OperatingSystem.IsMacOS() ? "Windows" : "macOS"));
            Assert.Contains(texts, s => s.Contains("No prompts at startup"));
        }
        finally { window.Close(); hub.Flush(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [AvaloniaFact] public void Cpu_top_shows_permission_exclusions_even_without_a_readable_top_app()
    {
        foreach (bool compact in new[] { false, true })
        {
            var settings = new SectionSettings { TopApp = true };
            var card = new MetricCard(MonitorSection.Cpu, compact, settings, false);
            var window = new Window { Width = compact ? 340 : 550, SizeToContent = SizeToContent.Height, Content = card };
            window.Show();
            try
            {
                var sample = Sample(DateTimeOffset.Now) with { InaccessibleProcessCount = 188, TopCpu = null };
                card.Update(sample, [sample], 60);
                Dispatcher.UIThread.RunJobs();
                var notice = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("188") == true);
                Assert.True(notice.IsVisible);
                Assert.True(notice.Bounds.Width <= card.Bounds.Width);
                Assert.NotNull(ToolTip.GetTip(notice));
                card.Update(sample with { InaccessibleProcessCount = 0 }, [sample], 60);
                Assert.False(notice.IsVisible);
                settings.TopApp = false;
                card.Update(sample, [sample], 60);
                Assert.False(notice.IsVisible);
            }
            finally { window.Close(); }
        }
    }
    private static MonitorSample Sample(DateTimeOffset time) => new(time, 24, Enumerable.Range(0,16).Select(i => i == 0 ? 72d : 20d+i).ToArray(),
        32L<<30,20L<<30,"/",1L<<40,410L<<30,128L<<20,42L<<20,24800000,3200000,
        new("Blender",12.4,2L<<30,0,0,0,0), new("Chrome",5,3L<<30,0,0,0,0),
        new("Code",1,1L<<30,18L<<20,32L<<20,0,0), new("Chrome",5,3L<<30,0,0,21L<<20,2L<<20), CompressedMemory: 7L<<30, SwapUsed: 2L<<30);
    private static (SettingsHub Hub, string Root) Hub()
    {
        string root = Path.Combine(Path.GetTempPath(),"cpsm-ui-"+Guid.NewGuid());
        var s = new AppSettings(); s.Appearance.Animation = false; s.Appearance.Opacity = 100;
        return (new(new AppDataStore(new(root,true)),s), root);
    }
    [AvaloniaFact] public void All_section_combinations_reflow_in_both_modes()
    {
        var (hub, root) = Hub(); var history = new SampleHistory(); history.Add(Sample(DateTimeOffset.Now),60);
        var w = new MonitorWindow(hub,history) { AllowClose = true }; w.Show();
        try
        {
            foreach (var mode in Enum.GetValues<MonitorMode>())
            for (int mask=0;mask<16;mask++)
            {
                hub.Update(s => { s.Monitor.Mode=mode; foreach(var section in Enum.GetValues<MonitorSection>()) s.Monitor.For(section).Visible=(mask&(1<<(int)section))!=0; },SettingsChange.BoardLayout);
                w.Update(history.Samples[0]); Dispatcher.UIThread.RunJobs();
                Assert.Equal(System.Numerics.BitOperations.PopCount((uint)mask),w.GetVisualDescendants().OfType<MetricCard>().Count());
                Assert.True(double.IsFinite(w.Height));
            }
            hub.Update(s => { s.Monitor.Mode=MonitorMode.Standard; s.Monitor.Cpu.Visible=true; s.Monitor.PerCore=true; },SettingsChange.BoardLayout);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(),t=>t.Text?.StartsWith("L15") == true);
        }
        finally { w.Close(); hub.Flush(); if(Directory.Exists(root))Directory.Delete(root,true); }
    }
    [AvaloniaFact] public void Missing_attribution_is_hidden_and_cpu_has_no_removed_subtitles()
    {
        var (hub, root)=Hub(); var history=new SampleHistory(); var sample=Sample(DateTimeOffset.Now) with {TopStorage=null,TopNetwork=null}; history.Add(sample,60);
        var w=new MonitorWindow(hub,history){AllowClose=true}; w.Show(); w.Update(sample); Dispatcher.UIThread.RunJobs();
        try
        {
            var texts=w.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text??"").ToArray();
            Assert.DoesNotContain(texts,t=>t.Contains("TOTAL USAGE")||t.Contains("LOGICAL CPUs")||t.Contains("UPTIME")||t.Contains("RECEIVE")||t=="SEND");
            Assert.Equal(2,texts.Count(t=>t.StartsWith("TOP  ")&&!string.IsNullOrWhiteSpace(t)));
            Assert.Contains(texts,t=>t.Contains(DateTime.Now.ToString("yyyy/MM/dd")));
        }
        finally { w.Close();hub.Flush();if(Directory.Exists(root))Directory.Delete(root,true); }
    }
    [AvaloniaFact] public void Storage_and_network_keep_their_height_after_the_first_top_app_in_both_modes()
    {
        foreach (var mode in Enum.GetValues<MonitorMode>())
        {
            var (hub, root) = Hub();
            hub.Update(s => s.Monitor.Mode = mode, SettingsChange.BoardLayout);
            var w = new MonitorWindow(hub, new SampleHistory()) { AllowClose = true };
            w.Show();
            try
            {
                var active = Sample(DateTimeOffset.Now);
                var idle = active with { TopStorage = null, TopNetwork = null };
                void Show(MonitorSample sample) { w.Update(sample); Dispatcher.UIThread.RunJobs(); }
                Show(idle);
                double initial = w.Height;
                Show(active with { TopNetwork = null });
                double storage = w.Height;
                Assert.True(storage > initial);
                Show(idle);
                Assert.Equal(storage, w.Height);
                Show(active);
                double both = w.Height;
                Assert.True(both > storage);
                for (int i = 0; i < 6; i++)
                {
                    Show(i % 2 == 0 ? idle : active);
                    Assert.Equal(both, w.Height);
                }
                Show(idle);
                Assert.DoesNotContain(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("TOP / ALL DISKS") == true);
                // Rebuilding cards must not discard the reserved rows.
                hub.Update(s => s.Monitor.PerCore = false, SettingsChange.BoardLayout);
                Dispatcher.UIThread.RunJobs();
                double rebuilt = w.Height;
                Show(active);
                Assert.Equal(rebuilt, w.Height);
                hub.Update(s => { s.Monitor.Storage.TopApp = false; s.Monitor.Network.TopApp = false; }, SettingsChange.BoardLayout);
                Dispatcher.UIThread.RunJobs();
                Assert.True(w.Height < rebuilt);
                hub.Update(s => { s.Monitor.Storage.TopApp = true; s.Monitor.Network.TopApp = true; }, SettingsChange.BoardLayout);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(rebuilt, w.Height);
            }
            finally { w.Close(); hub.Flush(); if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
    [AvaloniaFact] public void Context_menu_changes_mode_and_preserves_per_section_preferences()
    {
        var (hub, root) = Hub(); var history = new SampleHistory();
        var w = new MonitorWindow(hub, history) { AllowClose = true }; w.Show();
        try
        {
            var menu = w.ContextMenu!;
            menu.Open(w); Dispatcher.UIThread.RunJobs();
            var modes = (MenuItem)menu.Items[0]!;
            var compact = (MenuItem)modes.Items[1]!;
            compact.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(MonitorMode.Compact, hub.Current.Monitor.Mode);
            menu.Close();
            var cpu = w.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "CPU"));
            var entries = cpu.ItemsSource!.Cast<MenuItem>().ToArray();
            entries[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.False(hub.Current.Monitor.Cpu.TopApp);
            Assert.True(hub.Current.Monitor.Memory.TopApp);
            Assert.Equal(MonitorMode.Compact, hub.Current.Monitor.Mode);
        }
        finally { w.Close(); hub.Flush(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [AvaloniaFact] public void Context_menu_requests_permissions_and_disables_the_item_when_unavailable()
    {
        var (hub, root) = Hub(); bool available = true; int requests = 0;
        var w = new MonitorWindow(hub, new SampleHistory()) { AllowClose = true, CanRequestPermissions = () => available };
        w.PermissionsRequested += () => requests++; w.Show();
        try
        {
            var menu = w.ContextMenu!;
            var item = menu.Items.OfType<MenuItem>().Single(i => i.Header is string h && (h == "Request permissions…" || h == "権限を要求…"));
            menu.Open(w); Dispatcher.UIThread.RunJobs();
            Assert.True(item.IsEnabled);
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1, requests);
            menu.Close(); Dispatcher.UIThread.RunJobs();
            available = false;
            menu.Open(w); Dispatcher.UIThread.RunJobs();
            Assert.False(item.IsEnabled);
            menu.Close();
        }
        finally { w.Close(); hub.Flush(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [AvaloniaFact] public void Compact_fits_twelve_cores_and_wraps_additional_cores_without_clipping()
    {
        var (hub, root) = Hub();
        hub.Update(s => s.Monitor.Mode = MonitorMode.Compact, SettingsChange.BoardLayout);
        var w = new MonitorWindow(hub, new SampleHistory()) { AllowClose = true }; w.Show();
        try
        {
            Assert.Equal(340d, w.BodyWidth);
            foreach (int count in new[] { 12, 13, 24, 32 })
            {
                w.Update(Sample(DateTimeOffset.Now) with { Cores = Enumerable.Repeat(25d, count).ToArray() });
                Dispatcher.UIThread.RunJobs();
                var cores = w.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.UniformGrid>().Single(g => g.IsVisible);
                Assert.Equal(count, cores.Children.Count);
                Assert.Equal(cores.Children[0].Bounds.Y, cores.Children[11].Bounds.Y);
                if (count > 12) Assert.True(cores.Children[12].Bounds.Y > cores.Children[11].Bounds.Y);
                Assert.All(cores.Children, core => Assert.True(core.Bounds.Right <= cores.Bounds.Width + .1));
            }
        }
        finally { w.Close(); hub.Flush(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [AvaloniaFact] public void Memory_details_fit_both_modes_and_distinguish_zero_from_unavailable()
    {
        var (hub, root) = Hub();
        var w = new MonitorWindow(hub, new SampleHistory()) { AllowClose = true }; w.Show();
        try
        {
            foreach (var mode in Enum.GetValues<MonitorMode>())
            {
                hub.Update(s => s.Monitor.Mode = mode, SettingsChange.BoardLayout);
                foreach (long? swap in new long?[] { 0, 2L << 30, null })
                {
                    w.Update(Sample(DateTimeOffset.Now) with { CompressedMemory = 7L << 30, SwapUsed = swap });
                    Dispatcher.UIThread.RunJobs();
                    var texts = w.GetVisualDescendants().OfType<TextBlock>().ToArray();
                    var compressed = Assert.Single(texts, t => t.Text == "COMPRESSED  7 GB");
                    var used = Assert.Single(texts, t => t.Text == "SWAP USED  " + (swap is null ? "—" : swap == 0 ? "0 B" : "2 GB"));
                    var row = Assert.IsType<Grid>(compressed.Parent);
                    Assert.True(row.IsVisible);
                    Assert.Equal(compressed.Bounds.Y, used.Bounds.Y);
                    Assert.True(compressed.DesiredSize.Width <= row.ColumnDefinitions[0].ActualWidth);
                    Assert.True(used.DesiredSize.Width <= row.ColumnDefinitions[1].ActualWidth);
                    Assert.True(used.Bounds.Right <= row.Bounds.Width + .1);
                }
            }
        }
        finally { w.Close(); hub.Flush(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [AvaloniaFact] public void Capture_standard_compact_and_settings()
    {
        var output=Environment.GetEnvironmentVariable("CPSM_CAPTURE_DIR"); if(string.IsNullOrEmpty(output))return;
        Directory.CreateDirectory(output);var (hub,root)=Hub();var history=new SampleHistory();
        var time=DateTimeOffset.Now;
        for(int i=0;i<61;i++)history.Add(Sample(time.AddSeconds(i-60)) with {CpuPercent=24+Math.Sin(i*.8)*8,ReadBytesPerSecond=(120+Math.Sin(i)*40)*(1L<<20),WriteBytesPerSecond=(40+Math.Cos(i)*20)*(1L<<20)},60);
        var w=new MonitorWindow(hub,history){AllowClose=true}; w.Show();
        try
        {
            foreach(var mode in Enum.GetValues<MonitorMode>())
            {
                hub.Update(s=>s.Monitor.Mode=mode,SettingsChange.BoardLayout);w.Update(history.Samples[^1]);Dispatcher.UIThread.RunJobs();
                using var frame=w.CaptureRenderedFrame();Assert.NotNull(frame);frame.Save(Path.Combine(output,mode.ToString().ToLowerInvariant()+".png"));
            }
            IPlatformServices platform=OperatingSystem.IsMacOS()?new MacPlatformServices():new WindowsPlatformServices();
            using(platform)
            {
                var settings=new SettingsWindow(new(hub,platform,new(root,true),()=>w.Position,_=>{},()=>{}));settings.Show();Dispatcher.UIThread.RunJobs();
                using var frame=settings.CaptureRenderedFrame();Assert.NotNull(frame);frame.Save(Path.Combine(output,"settings.png"));
                settings.ShowAdvanced(); Dispatcher.UIThread.RunJobs();
                using var advanced = settings.CaptureRenderedFrame(); Assert.NotNull(advanced); advanced.Save(Path.Combine(output,"advanced.png"));
                settings.Close();
            }
        }
        finally{w.Close();hub.Flush();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
