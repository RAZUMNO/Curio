using System.Text.Json.Nodes;
using Curio.App.Services;
using Curio.Data.Tests;

namespace Curio.App.Tests;

public class AppSettingsStoreTests
{
    [Fact]
    public void Missing_file_loads_defaults()
    {
        using var tmp = new TempDir();
        var settings = new AppSettingsStore(Path.Combine(tmp.Path, "Curio", "settings.json")).Load();

        Assert.Equal(new AppSettings(), settings);
        Assert.Null(settings.LastLibraryPath);
        Assert.False(settings.DeleteOriginals);
        Assert.Null(settings.PlayInGrid);   // null follows the Windows animation setting
        Assert.True(settings.PlayWhileScrolling);
    }

    [Fact]
    public void Round_trips()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "Curio", "settings.json");   // the folder is made on the first save
        var store = new AppSettingsStore(path);
        var saved = new AppSettings { LastLibraryPath = @"D:\Pictures\Curio library", DeleteOriginals = true, PlayInGrid = PlayInGrid.GifsAndVideos };

        store.Save(saved);

        Assert.Equal(saved, new AppSettingsStore(path).Load());
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));   // no temp file stays

        store.Save(saved with { PlayInGrid = null });
        Assert.Null(store.Load().PlayInGrid);
    }

    [Fact]
    public void Play_while_scrolling_is_on_unless_the_file_says_off()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var store = new AppSettingsStore(path);
        File.WriteAllText(path, "{ \"DeleteOriginals\": true }");   // written before the setting existed

        Assert.True(store.Load().PlayWhileScrolling);

        store.Save(store.Load() with { PlayWhileScrolling = false });
        Assert.False(store.Load().PlayWhileScrolling);
    }

    [Fact]
    public void Corrupt_file_loads_defaults_and_keeps_a_copy()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        File.WriteAllText(path, "{ \"LastLibraryPath\": ");   // cut off in the middle
        var store = new AppSettingsStore(path);

        Assert.Equal(new AppSettings(), store.Load());

        Assert.Equal("{ \"LastLibraryPath\": ", File.ReadAllText(Path.Combine(tmp.Path, "settings.corrupt.json")));
        store.Save(new AppSettings { DeleteOriginals = true });   // the next save writes a fresh file
        Assert.True(store.Load().DeleteOriginals);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "settings.corrupt.json")));
    }

    [Theory]
    [InlineData("\"GetUpdates\": \"yes\", \"GetTestVersions\": 1, \"LastUpdateLook\": \"x\", \"UpdateTried\": 7")]
    [InlineData("\"GetUpdates\": null, \"GetTestVersions\": null, \"LastUpdateLook\": 1.5, \"UpdateTried\": [\"0.2.0\"]")]
    [InlineData("\"GetUpdates\": {\"a\": [1]}, \"GetTestVersions\": [], \"LastUpdateLook\": 1e40, \"UpdateTried\": \"\\ud800\"")]
    public void Odd_update_settings_keep_the_other_settings(string odd)
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        File.WriteAllText(path, $"{{ {odd}, \"LastLibraryPath\": \"kept\" }}");

        var settings = new AppSettingsStore(path).Load();

        Assert.Equal(new AppSettings { LastLibraryPath = "kept" }, settings);
        Assert.True(settings.GetUpdates);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "settings.corrupt.json")));
    }

    // A file of a newer Curio, or one edited by hand: each entry in turn is odd, and all the others stay. Every entry of
    // AppSettings has to be listed here, which the first line checks.
    [Fact]
    public void An_odd_value_in_any_entry_keeps_all_the_others()
    {
        // The entry, a value that is not its default, and what it may wrongly hold.
        string[] notText = ["7", "true", "null", "[\"a\"]", "{\"a\": [1]}", "\"\\ud800\""];
        string[] notSwitch = ["7", "\"yes\"", "null", "[]", "{\"a\": [1]}"];
        var entries = new (string Name, string Value, string[] Odd)[]
        {
            ("LastLibraryPath", "\"kept\"", notText),
            ("DeleteOriginals", "true", notSwitch),
            ("PlayInGrid", "\"GifsOnly\"", ["\"Later\"", "\"7\"", "\"Off, GifsOnly\"", "7", "1.5", "1e40", "true", "[]", "{}", "\"\\ud800\""]),
            ("PlayWhileScrolling", "false", notSwitch),
            ("IncludeSubfolders", "false", notSwitch),
            ("RecreateFolders", "false", notSwitch),
            ("ExportPattern", "\"{n}\"", notText),
            ("Theme", "\"other\"", notText),
            ("ThemeMode", "\"dark\"", notText),
            ("FontsAsked", "\"harmonyos-sans\"", notText),
            ("GetUpdates", "false", notSwitch),
            ("GetTestVersions", "true", notSwitch),
            ("LastUpdateLook", "5", ["\"x\"", "1.5", "1e40", "true", "null", "[]"]),
            ("UpdateTried", "\"0.2.0\"", notText),
            ("UpdateMarkSeenFor", "\"0.1.0\"", notText),
            ("UpdateMarkIsTest", "true", notSwitch),
        };
        Assert.Equal(
            typeof(AppSettings).GetProperties().Where(p => p.SetMethod is not null && p.Name != "Unknown").Select(p => p.Name).Order(),
            entries.Select(e => e.Name).Order());
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        AppSettings Read(IEnumerable<(string Name, string Value)> file)
        {
            File.WriteAllText(path, "{" + string.Join(",", file.Select(e => $"\"{e.Name}\": {e.Value}")) + "}");
            return new AppSettingsStore(path).Load();
        }

        var full = entries.Select(e => (e.Name, e.Value)).ToList();
        var defaults = new AppSettings();
        foreach (var (name, _, odd) in entries)
        {
            var property = typeof(AppSettings).GetProperty(name)!;
            var others = Read(full.Where(e => e.Name != name));
            Assert.Equal(property.GetValue(defaults), property.GetValue(others));
            foreach (var value in odd)
            {
                var settings = Read(full.Select(e => e.Name == name ? (name, value) : e));

                Assert.True(others == settings, $"{name}: {value} gave {settings}");
            }
        }

        Assert.False(File.Exists(Path.Combine(tmp.Path, "settings.corrupt.json")));
    }

    [Fact]
    public void Unknown_words_and_entries_cost_nothing_and_the_entries_are_written_back()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        File.WriteAllText(path, """
            {
              "LastLibraryPath": "kept", "PlayInGrid": "Everything", "Theme": "neon", "ThemeMode": "sepia",
              "GetUpdates": false, "GetTestVersions": true,
              "NewSwitch": true, "NewList": [1, {"a": "b"}], "NewNothing": null, "NewWord": "w"
            }
            """);
        var store = new AppSettingsStore(path);

        store.Update(s => s with { DeleteOriginals = true });

        var settings = new AppSettingsStore(path).Load();
        Assert.Equal("kept", settings.LastLibraryPath);
        Assert.Null(settings.PlayInGrid);
        Assert.Equal("neon", settings.Theme);
        Assert.Equal("sepia", settings.ThemeMode);
        Assert.False(settings.GetUpdates);
        Assert.True(settings.GetTestVersions);
        Assert.True(settings.DeleteOriginals);
        var written = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.True((bool)written["NewSwitch"]!);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[1, {"a": "b"}]"""), written["NewList"]));
        Assert.True(written.AsObject().ContainsKey("NewNothing"));
        Assert.Equal("w", (string?)written["NewWord"]);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "settings.corrupt.json")));
    }

    [Theory]
    [InlineData("\"Odd\": \"\\ud800\"")]
    [InlineData("\"\\ud800\": 1")]
    public void An_unknown_entry_that_is_no_text_stops_neither_reading_nor_writing(string entry)
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        File.WriteAllText(path, $"{{ \"LastLibraryPath\": \"kept\", {entry} }}");
        var store = new AppSettingsStore(path);

        store.Update(s => s with { DeleteOriginals = true });

        Assert.True(store.Load().DeleteOriginals);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("\"GetTestVersions\": null", null)]
    [InlineData("\"GetTestVersions\": \"true\"", null)]
    [InlineData("\"GetTestVersions\": 0", null)]
    [InlineData("\"GetTestVersions\": true", true)]
    [InlineData("\"GetTestVersions\": false", false)]
    public void The_test_versions_choice_is_told_from_no_choice(string entry, bool? choice)
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        File.WriteAllText(path, $"{{ {entry} }}");
        var store = new AppSettingsStore(path);

        Assert.Equal(choice, store.Load().GetTestVersions);

        // A save keeps what there is, and no choice stays none.
        store.Update(s => s with { DeleteOriginals = true });
        Assert.Equal(choice, new AppSettingsStore(path).Load().GetTestVersions);
    }

    [Theory]
    [InlineData("", null, false)]
    [InlineData("\"UpdateMarkSeenFor\": null, \"UpdateMarkIsTest\": null", null, false)]
    [InlineData("\"UpdateMarkSeenFor\": 1, \"UpdateMarkIsTest\": \"true\"", null, false)]
    [InlineData("\"UpdateMarkSeenFor\": [\"0.1.0\"], \"UpdateMarkIsTest\": 1", null, false)]
    [InlineData("\"UpdateMarkSeenFor\": \"0.1.0\", \"UpdateMarkIsTest\": true", "0.1.0", true)]
    public void The_mark_of_the_running_version_is_read_leniently(string entries, string? seenFor, bool test)
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        File.WriteAllText(path, $"{{ \"LastLibraryPath\": \"kept\"{(entries == "" ? "" : ", ")}{entries} }}");

        var settings = new AppSettingsStore(path).Load();

        Assert.Equal(("kept", seenFor, test), (settings.LastLibraryPath, settings.UpdateMarkSeenFor, settings.UpdateMarkIsTest));
    }

    [Fact]
    public void The_update_settings_round_trip()
    {
        using var tmp = new TempDir();
        var store = new AppSettingsStore(Path.Combine(tmp.Path, "settings.json"));
        var saved = new AppSettings
        {
            GetUpdates = false, GetTestVersions = true, LastUpdateLook = 1_800_000_000_000, UpdateTried = "0.2.0",
            UpdateMarkSeenFor = "0.1.0", UpdateMarkIsTest = true,
        };

        store.Save(saved);
        Assert.Equal(saved, store.Load());

        store.Save(new AppSettings());
        Assert.Equal(new AppSettings(), store.Load());
    }

    [Fact]
    public void Write_is_atomic()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var store = new AppSettingsStore(path);
        var before = new AppSettings { LastLibraryPath = @"C:\Library", DeleteOriginals = true };
        store.Save(before);

        // The temp file cannot be written (a folder is in its place), so the save throws before it touches settings.json.
        Directory.CreateDirectory(path + ".tmp");
        Assert.ThrowsAny<Exception>(() => store.Save(before with { LastLibraryPath = @"C:\Other" }));

        Assert.Equal(before, store.Load());
    }

    [Fact]
    public void Default_path_is_under_the_local_application_data_folder()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Curio", "settings.json");

        Assert.Equal(expected, AppSettingsStore.DefaultPath());
    }

    [Fact]
    public void An_update_of_a_file_that_cannot_be_read_writes_nothing_and_throws()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        new AppSettingsStore(path).Save(new AppSettings { LastLibraryPath = "kept", ExportPattern = "{n}" });
        var store = new AppSettingsStore(path);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => store.Update(s => s with { DeleteOriginals = true }));
            Assert.Equal(new AppSettings(), store.Load());   // a plain read still gives the defaults
        }

        Assert.Equal(new AppSettings { LastLibraryPath = "kept", ExportPattern = "{n}" }, store.Load());
    }

    [Fact]
    public void An_update_reads_again_when_the_file_is_free_shortly_after()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        new AppSettingsStore(path).Save(new AppSettings { LastLibraryPath = "kept" });
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var store = new AppSettingsStore(path) { Wait = _ => held.Dispose() };

        store.Update(s => s with { DeleteOriginals = true });

        Assert.Equal(new AppSettings { LastLibraryPath = "kept", DeleteOriginals = true }, store.Load());
    }

    [Fact]
    public void A_file_that_is_gone_or_corrupt_says_nothing()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var waits = 0;
        var store = new AppSettingsStore(path) { Wait = _ => waits++ };

        Assert.Null(store.LoadStored());
        Assert.Equal(4, waits);
        File.WriteAllText(path, "{ \"GetUpd");
        Assert.Null(store.LoadStored());
        Assert.True(File.Exists(Path.Combine(tmp.Path, "settings.corrupt.json")));
    }

    [Fact]
    public void A_file_that_is_missing_for_a_moment_is_read_again()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var store = new AppSettingsStore(path) { Wait = _ => new AppSettingsStore(path).Save(new AppSettings { GetUpdates = false }) };

        Assert.False(store.LoadStored()!.GetUpdates);
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("corrupt")]
    public void A_write_after_the_file_is_gone_or_corrupt_keeps_what_it_held(string how)
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var store = new AppSettingsStore(path);
        store.Save(new AppSettings { GetUpdates = false });
        if (how == "gone") File.Delete(path);
        else File.WriteAllText(path, "{ \"GetUpd");

        store.Update(s => s with { LastLibraryPath = "library" });

        Assert.False(store.Load().GetUpdates);
        Assert.Equal("library", store.Load().LastLibraryPath);
    }

    [Theory]
    [InlineData("gone", "forget")]
    [InlineData("corrupt", "forget")]
    [InlineData("gone", "untick")]
    [InlineData("corrupt", "untick")]
    public void What_was_removed_from_a_file_that_is_gone_or_corrupt_does_not_come_back(string how, string what)
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var store = new AppSettingsStore(path);
        store.Save(new AppSettings { LastLibraryPath = "library", DeleteOriginals = true });
        if (how == "gone") File.Delete(path);
        else File.WriteAllText(path, "{ \"LastLib");
        Func<AppSettings, AppSettings> remove = what == "forget"
            ? s => s with { LastLibraryPath = null }
            : s => s with { DeleteOriginals = false };

        // As the view models do it: written only when the read says something else.
        if (remove(store.Load()) != store.Load()) store.Update(remove);
        store.Update(s => s with { ExportPattern = "{n}" });

        var expected = remove(new AppSettings { LastLibraryPath = "library", DeleteOriginals = true }) with { ExportPattern = "{n}" };
        Assert.Equal(expected, store.Load());
    }

    [Theory]
    [InlineData("update")]
    [InlineData("load stored")]
    public void Others_are_not_kept_waiting_while_a_read_is_tried_again(string call)
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        new AppSettingsStore(path).Save(new AppSettings { LastLibraryPath = "kept" });
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        AppSettingsStore store = null!;
        var answered = false;
        store = new AppSettingsStore(path)
        {
            Wait = _ =>
            {
                // On another thread, as the UI thread is while a write tries again.
                answered = Task.Run(store.Load).Wait(TimeSpan.FromSeconds(5));
                held.Dispose();
            },
        };

        if (call == "update") store.Update(s => s with { DeleteOriginals = true });
        else Assert.Equal("kept", store.LoadStored()!.LastLibraryPath);

        Assert.True(answered);
    }
}
