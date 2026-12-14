using System.IO;
using System.Text.Json.Nodes;
using NewStart.Models;
using NewStart.Services;

namespace NewStart.Tests
{
    public class SettingsLoadingTests : IDisposable
    {
        private readonly TempFolder _dir = new();

        public void Dispose() => _dir.Dispose();

        private string SettingsFile => Path.Combine(_dir.Path, "settings.json");

        private SettingsService Loaded()
        {
            var service = new SettingsService(_dir.Path);
            service.Load();
            return service;
        }

        [Fact]
        public void No_file_means_defaults()
        {
            var s = Loaded().Settings;

            Assert.Equal(5, s.PinnedColumns);
            Assert.True(s.SearchWeb);
            Assert.True(s.IndexFileNames);
            Assert.Empty(s.PinnedApps);
        }

        [Fact]
        public void Out_of_range_values_are_brought_back_in()
        {
            File.WriteAllText(SettingsFile, """
                { "PinnedColumns": 99, "RecommendedCount": -3, "MenuHeight": 1e9, "PinnedGroups": [] }
                """);

            var s = Loaded().Settings;

            Assert.Equal(8, s.PinnedColumns);
            Assert.Equal(0, s.RecommendedCount);
            Assert.Equal(4000, s.MenuHeight);
        }

        [Fact]
        public void Nulls_in_a_damaged_file_are_cleaned_out()
        {
            File.WriteAllText(SettingsFile, """
                {
                  // comments and trailing commas are tolerated, as a hand edit might leave them
                  "PinnedApps": [ null, { "Id": "a", "Name": null, "Path": null } ],
                  "PinnedGroups": [ null, { "Name": null, "Apps": null } ],
                  "LaunchCounts": null,
                  "WinXItems": null,
                  "FooterButtons": [ "NoSuchButton", "explorer", "Explorer" ],
                }
                """);

            var s = Loaded().Settings;

            var pin = Assert.Single(s.PinnedApps);
            Assert.Equal("a", pin.Id);
            Assert.Equal(string.Empty, pin.Name);
            Assert.Equal(string.Empty, pin.Path);

            var group = Assert.Single(s.PinnedGroups);
            Assert.Equal(string.Empty, group.Name);
            Assert.Empty(group.Apps);

            Assert.NotNull(s.LaunchCounts);
            Assert.NotEmpty(s.WinXItems);
            Assert.DoesNotContain("NoSuchButton", s.FooterButtons);
            Assert.Equal(s.FooterButtons.Count, s.FooterButtons.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void An_unreadable_file_is_kept_and_defaults_are_used()
        {
            File.WriteAllText(SettingsFile, "{ this is not json");

            var s = Loaded().Settings;

            Assert.Equal(5, s.PinnedColumns);
            var kept = Assert.Single(Directory.GetFiles(_dir.Path, "settings.unreadable-*.json"));
            Assert.Equal("{ this is not json", File.ReadAllText(kept));
        }

        [Fact]
        public void Nothing_is_written_before_load()
        {
            var service = new SettingsService(_dir.Path);
            service.Save();
            service.Dispose();

            Assert.False(File.Exists(SettingsFile));
        }

        [Fact]
        public void The_one_custom_footer_button_of_old_builds_is_carried_over()
        {
            File.WriteAllText(SettingsFile, """
                { "CustomFooterTarget": " C:\\Tools ", "CustomFooterLabel": "Tools", "ShowCustomFooterButton": true }
                """);

            var s = Loaded().Settings;

            var button = Assert.Single(s.CustomFooterButtons);
            Assert.Equal(@"C:\Tools", button.Target);
            Assert.Contains(button.Key, s.FooterButtons);
            Assert.Null(s.CustomFooterTarget);
        }
    }

    public class PinTests : IDisposable
    {
        private readonly TempFolder _dir = new();

        public void Dispose() => _dir.Dispose();

        private static AppSettings WithPins()
        {
            var s = new AppSettings();
            s.PinnedApps.Add(new PinnedApp { Id = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", Name = "Calculator", Order = 0 });
            s.PinnedApps.Add(new PinnedApp { Name = "Reports", Path = @"C:\Reports", Kind = PinKind.Directory, OpenInStart = true, Order = 1, Size = TileSpan.Wide });
            s.PinnedApps.Add(new PinnedApp
            {
                Name  = "Tools",
                Order = 2,
                Items = new List<PinnedApp> { new() { Id = "notepad", Name = "Notepad" } },
            });
            s.PinnedGroups.Add(new PinnedGroup
            {
                Name = "Work",
                Order = 0,
                Apps = new List<PinnedApp> { new() { Name = "Intranet", Path = "https://intranet", Kind = PinKind.Web } },
            });
            return s;
        }

        [Fact]
        public void Pins_survive_a_save_and_a_load()
        {
            var first = new SettingsService(_dir.Path);
            first.Load();
            first.Import(WithPins(), "test");

            var s = new SettingsService(_dir.Path);
            s.Load();
            var pins = s.Settings.PinnedApps;

            Assert.Equal(new[] { "Calculator", "Reports", "Tools" }, pins.Select(p => p.Name));
            Assert.Equal(PinKind.App, pins[0].Kind);
            Assert.False(pins[0].IsLink);

            Assert.Equal(PinKind.Directory, pins[1].Kind);
            Assert.True(pins[1].OpenInStart);
            Assert.Equal(TileSpan.Wide, pins[1].Size);
            Assert.True(pins[1].IsLink);

            Assert.True(pins[2].IsFolder);
            Assert.Equal("Notepad", Assert.Single(pins[2].Items!).Name);

            var group = Assert.Single(s.Settings.PinnedGroups);
            Assert.Equal("Work", group.Name);
            Assert.Equal(PinKind.Web, Assert.Single(group.Apps).Kind);
        }

        [Fact]
        public void An_app_pin_is_written_the_way_older_builds_wrote_it()
        {
            var service = new SettingsService(_dir.Path);
            service.Load();
            service.Import(WithPins(), "test");

            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(_dir.Path, "settings.json")))!;
            var app  = json["PinnedApps"]![0]!.AsObject();
            var link = json["PinnedApps"]![1]!.AsObject();

            Assert.False(app.ContainsKey("Kind"));
            Assert.False(app.ContainsKey("Size"));
            Assert.False(app.ContainsKey("Items"));
            Assert.Equal("Directory", (string?)link["Kind"]);
        }

        [Fact]
        public void A_pin_from_before_kinds_existed_loads_as_an_app()
        {
            File.WriteAllText(Path.Combine(_dir.Path, "settings.json"), """
                { "PinnedApps": [ { "Id": "x", "Name": "Old", "Path": "C:\\old.lnk", "Order": 0 } ] }
                """);

            var service = new SettingsService(_dir.Path);
            service.Load();

            var pin = Assert.Single(service.Settings.PinnedApps);
            Assert.Equal(PinKind.App, pin.Kind);
            Assert.False(pin.IsFolder);
        }

        [Fact]
        public void Null_pins_inside_a_folder_tile_are_dropped()
        {
            File.WriteAllText(Path.Combine(_dir.Path, "settings.json"), """
                { "PinnedApps": [ { "Name": "Folder", "Items": [ null, { "Name": "Inner", "Id": null } ] } ] }
                """);

            var service = new SettingsService(_dir.Path);
            service.Load();

            var inner = Assert.Single(service.Settings.PinnedApps[0].Items!);
            Assert.Equal("Inner", inner.Name);
            Assert.Equal(string.Empty, inner.Id);
        }
    }

    public class BackupTests : IDisposable
    {
        private readonly TempFolder _dir = new();

        public void Dispose() => _dir.Dispose();

        [Fact]
        public void A_backup_restores_pins_layout_and_settings()
        {
            var here = new SettingsService(_dir.Folder("pc1"));
            here.Load();
            here.Settings.PinnedColumns = 7;
            here.Settings.Layout        = MenuLayout.Standard;
            here.Settings.Theme         = ThemeMode.Dark;
            here.Settings.PinnedApps.Add(new PinnedApp { Id = "calc", Name = "Calculator" });
            here.Settings.PinnedGroups.Add(new PinnedGroup { Name = "Games" });

            var file = Path.Combine(_dir.Path, "backup.json");
            here.Export(file);

            var there = new SettingsService(_dir.Folder("pc2"));
            there.Load();
            Assert.True(there.Import(file, out string error), error);

            Assert.Equal(7, there.Settings.PinnedColumns);
            Assert.Equal(MenuLayout.Standard, there.Settings.Layout);
            Assert.Equal(ThemeMode.Dark, there.Settings.Theme);
            Assert.Equal("Calculator", Assert.Single(there.Settings.PinnedApps).Name);
            Assert.Equal("Games", Assert.Single(there.Settings.PinnedGroups).Name);

            // And it was saved there, not only swapped in memory.
            var reloaded = new SettingsService(_dir.Folder("pc2"));
            reloaded.Load();
            Assert.Equal(7, reloaded.Settings.PinnedColumns);
        }

        [Fact]
        public void Start_with_Windows_stays_as_this_pc_has_it()
        {
            var source = new SettingsService(_dir.Folder("pc1"));
            source.Load();
            source.Settings.StartWithWindows = true;
            var file = Path.Combine(_dir.Path, "backup.json");
            source.Export(file);

            var target = new SettingsService(_dir.Folder("pc2"));
            target.Load();
            target.Settings.StartWithWindows = false;

            Assert.True(target.Import(file, out _));
            Assert.False(target.Settings.StartWithWindows);
        }

        [Theory]
        [InlineData("""{ "Theme": "Dark" }""")]
        [InlineData("""[ 1, 2, 3 ]""")]
        [InlineData("""not json at all""")]
        public void A_file_that_is_not_a_backup_changes_nothing(string content)
        {
            var service = new SettingsService(_dir.Folder("pc"));
            service.Load();
            service.Settings.PinnedColumns = 6;

            var file = Path.Combine(_dir.Path, "other.json");
            File.WriteAllText(file, content);

            Assert.False(service.Import(file, out string error));
            Assert.Equal("That file is not a NewStart backup.", error);
            Assert.Equal(6, service.Settings.PinnedColumns);
        }

        [Fact]
        public void Restoring_raises_replaced_so_open_windows_rebuild()
        {
            var service = new SettingsService(_dir.Folder("pc"));
            service.Load();
            var file = Path.Combine(_dir.Path, "backup.json");
            service.Export(file);

            int replaced = 0;
            service.Replaced += (_, _) => replaced++;
            service.Import(file, out _);

            Assert.Equal(1, replaced);
        }
    }

    public class ProfileTests : IDisposable
    {
        private readonly TempFolder _dir = new();

        public void Dispose() => _dir.Dispose();

        [Fact]
        public void A_profile_round_trips_and_keeps_machine_settings()
        {
            var service = new SettingsService(_dir.Path);
            service.Load();
            service.Settings.PinnedColumns = 6;
            Assert.True(service.SaveProfile("Work", out _));
            Assert.Equal(new[] { "Work" }, service.ListProfiles());
            Assert.True(service.MatchesProfile("Work"));

            service.Settings.PinnedColumns    = 4;
            service.Settings.StartWithWindows = true;
            Assert.False(service.MatchesProfile("Work"));

            Assert.True(service.SwitchToProfile("Work", out _));
            Assert.Equal(6, service.Settings.PinnedColumns);
            Assert.True(service.Settings.StartWithWindows);
            Assert.Equal("Work", service.Settings.ActiveProfile);
        }

        [Theory]
        [InlineData(@"..\settings")]
        [InlineData(@"C:\Windows\win")]
        [InlineData("")]
        public void Names_that_would_leave_the_profiles_folder_are_refused(string name)
        {
            var service = new SettingsService(_dir.Path);
            service.Load();

            Assert.False(service.SwitchToProfile(name, out _));
            Assert.False(service.DeleteProfile(name, out _));
        }
    }

    public class DataLocationTests : IDisposable
    {
        private readonly TempFolder _dir = new();

        public void Dispose() => _dir.Dispose();

        [Fact]
        public void A_writable_folder_is_usable_and_left_clean()
        {
            var data = Path.Combine(_dir.Path, DataLocation.PortableFolderName);

            Assert.True(DataLocation.CanWriteTo(_dir.Path, data));
            Assert.True(Directory.Exists(data));
            Assert.Empty(Directory.GetFileSystemEntries(data));
        }

        [Fact]
        public void A_folder_that_cannot_be_made_is_not_usable()
        {
            // A file standing where the folder would go.
            var blocker = _dir.File("NewStart data");

            Assert.False(DataLocation.CanWriteTo(_dir.Path, blocker));
        }

        [Fact]
        public void A_build_from_source_keeps_its_data_in_appdata()
        {
            // The test host is not the published single-file exe, so this is a source build.
            Assert.False(DataLocation.IsPortable);
            Assert.Equal(DataLocation.AppDataDirectory, DataLocation.Directory);
            Assert.Equal(DataLocation.AppDataDirectory, SettingsService.DataDirectory);
        }
    }
}
