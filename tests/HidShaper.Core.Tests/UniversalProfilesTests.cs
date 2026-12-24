using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Storage;
using Xunit;

namespace HidShaper.Core.Tests;

public class AppPathsTests
{
    private static string NewTempDir(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), "hidshaper-" + name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void Writable_App_Root_Is_Portable_And_Has_Priority()
    {
        var app = NewTempDir("app");
        var system = NewTempDir("system");
        try
        {
            var paths = AppPaths.Create(app, system);
            Assert.True(paths.AppRootWritable);
            Assert.True(paths.IsPortable);
            Assert.Equal(app, paths.WriteRoot);
            Assert.Equal(Path.Combine(app, "mappings"), paths.ProfilesRoot);
            Assert.Equal(Path.Combine(app, "mappings", "profiles"), paths.MappingsRoot);
            Assert.Equal(Path.Combine(app, "mappings", "devices"), paths.DevicesRoot);
            Assert.Equal(Path.Combine(app, "dump.jsonl"), paths.DumpPath);
            Assert.Equal(
                [Path.Combine(app, "mappings"), Path.Combine(system, "mappings")],
                paths.ProfileRoots);

            Assert.True(paths.TryWriteAllText("settings.json", "{}"));
            Assert.True(File.Exists(Path.Combine(app, "settings.json")));
            Assert.False(File.Exists(Path.Combine(system, "settings.json")));
        }
        finally
        {
            Directory.Delete(app, recursive: true);
            Directory.Delete(system, recursive: true);
        }
    }

    [Fact]
    public void Read_In_Only_App_Root_Falls_Back_To_System_Root()
    {
        var app = NewTempDir("app");
        var system = NewTempDir("system");
        try
        {
            var paths = new AppPaths(app, system, appWritable: false);
            Assert.False(paths.IsPortable);
            Assert.Equal(system, paths.WriteRoot);
            Assert.Equal(
                [Path.Combine(app, "mappings"), Path.Combine(system, "mappings")],
                paths.ProfileRoots);
            Assert.Equal(
                [Path.Combine(app, "lcd.json"), Path.Combine(system, "lcd.json")],
                paths.ReadCandidates("lcd.json"));

            File.WriteAllText(Path.Combine(app, "lcd.json"), "{\"app\":true}");
            Assert.Equal(Path.Combine(app, "lcd.json"), paths.FindExistingFile("lcd.json"));
            File.WriteAllText(Path.Combine(system, "lcd.json"), "{\"system\":true}");
            // Files next to the exe always win over %LOCALAPPDATA%.
            Assert.Equal(Path.Combine(app, "lcd.json"), paths.FindExistingFile("lcd.json"));
            Assert.Equal(Path.Combine(app, "lcd.json"), paths.ResolveFile("lcd.json"));
            Assert.Equal(Path.Combine(system, "settings.json"), paths.ResolveFile("settings.json"));

            Assert.True(paths.TryWriteAllText("lcd.json", "{\"saved\":true}"));
            Assert.Equal("{\"saved\":true}", File.ReadAllText(Path.Combine(app, "lcd.json")));
            Assert.Equal("{\"system\":true}", File.ReadAllText(Path.Combine(system, "lcd.json")));
            Assert.True(paths.TryWriteAllText("new.log", "new"));
            Assert.Equal("new", File.ReadAllText(Path.Combine(system, "new.log")));
            Assert.False(File.Exists(Path.Combine(app, "new.log")));
        }
        finally
        {
            Directory.Delete(app, recursive: true);
            Directory.Delete(system, recursive: true);
        }
    }

    [Fact]
    public void Failed_Portable_Write_Switches_To_System_Root()
    {
        var parent = NewTempDir("fallback");
        try
        {
            var blocker = Path.Combine(parent, "not-a-directory");
            File.WriteAllText(blocker, "x");
            var system = Path.Combine(parent, "system");
            var paths = new AppPaths(blocker, system, appWritable: true);
            Assert.True(paths.IsPortable);

            string? warning = null;
            Assert.True(paths.TryWriteAllText("settings.json", "{\"ok\":true}", message => warning = message));
            Assert.False(paths.IsPortable);
            Assert.Equal(system, paths.WriteRoot);
            Assert.Equal("{\"ok\":true}", File.ReadAllText(Path.Combine(system, "settings.json")));
            Assert.NotNull(warning);
            Assert.Contains("using", warning);
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }
}

public class MergedProfileLoadingTests
{
    [Fact]
    public void Earlier_Root_Wins_And_Conflict_Is_A_Warning()
    {
        using var builtIn = new TempProfiles();
        var overrideRoot = Path.Combine(Path.GetTempPath(), "hidshaper-override-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(overrideRoot, "devices"));
        try
        {
            File.WriteAllText(Path.Combine(overrideRoot, "devices", "spacepilot.json"),
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "spacepilot",
                  "label": "Portable SpacePilot override",
                  "source": { "any": true }
                }
                """);

            var portableFirst = ProfileLoader.LoadMany([overrideRoot, builtIn.Root]);
            Assert.Equal("Portable SpacePilot override", portableFirst.Devices["spacepilot"].Document.Label);
            Assert.Contains(portableFirst.Mappings.Keys, id => id == "spacepilot-to-spacemouse-pro-wireless");
            Assert.Contains(portableFirst.Problems, p =>
                p.Severity == ProblemSeverity.Warning && p.Message.Contains("duplicate device id 'spacepilot'"));

            var builtInFirst = ProfileLoader.LoadMany([builtIn.Root, overrideRoot]);
            Assert.Equal("Logitech SpacePilot", builtInFirst.Devices["spacepilot"].Document.Label);
            Assert.Contains(builtInFirst.Problems, p =>
                p.Severity == ProblemSeverity.Warning && p.Message.Contains("duplicate device id 'spacepilot'"));
        }
        finally
        {
            Directory.Delete(overrideRoot, recursive: true);
        }
    }

    [Fact]
    public void Missing_User_Root_Is_Skipped()
    {
        using var builtIn = new TempProfiles();
        var missing = Path.Combine(Path.GetTempPath(), "hidshaper-missing-" + Guid.NewGuid().ToString("N"));
        var catalog = ProfileLoader.LoadMany([builtIn.Root, missing]);
        Assert.Empty(catalog.Problems);
        Assert.Equal([builtIn.Root], catalog.Roots);
        Assert.Equal(17, catalog.Devices.Count);
    }
}

public class UniversalReadTests
{
    private static readonly UsbDeviceInfo Info = new();
    private sealed record UsbDeviceInfo
    {
        public HidDeviceInfo Value { get; } = new(
            "\\\\?\\hid#test", 0x046D, 0xC625, 0x0100, 0x0001, 0x0006, 0, "Logitech", "Keyboard", "", 9, 0, 0);
    }

    [Fact]
    public void Empty_And_Any_Read_Match_Every_Hid_Collection()
    {
        var info = Info.Value;
        Assert.True(SourceFactory.Matches(new SourceBlock(), info));
        Assert.True(SourceFactory.Matches(new SourceBlock { Any = true }, info));
        Assert.Equal(0, SourceFactory.Specificity(new SourceBlock { Any = true }));
    }

    [Fact]
    public void Only_Specified_Fields_Are_Matched()
    {
        var info = Info.Value;
        var byUsage = new SourceBlock { UsagePage = "0001", Usage = "0006" };
        Assert.True(SourceFactory.Matches(byUsage, info));
        Assert.False(SourceFactory.Matches(byUsage, info with { Usage = 0x0002 }));
        Assert.Equal(2, SourceFactory.Specificity(byUsage));

        Assert.True(SourceFactory.Matches(new SourceBlock { Vid = "046D" }, info));
        Assert.False(SourceFactory.Matches(new SourceBlock { Vid = "256F" }, info));
        Assert.True(SourceFactory.Matches(new SourceBlock { Pid = "C625" }, info));
        Assert.False(SourceFactory.Matches(new SourceBlock { Vid = "zzzz" }, info));
        Assert.False(SourceFactory.Matches(new SourceBlock { UsagePage = "0001", Usage = "0006", Interface = 1 }, info));
        Assert.Equal(3, SourceFactory.Specificity(new SourceBlock { UsagePage = "0001", Usage = "0006", Interface = 0 }));
    }

    [Fact]
    public void Usage_Only_Read_Is_Valid()
    {
        using var t = new TempProfiles().Add(
            "devices/usage-kb.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "usage-kb",
              "source": { "usagePage": "0001", "usage": "0006" }
            }
            """);
        var report = t.Validate();
        Assert.DoesNotContain(report.Problems, p => p.File == "devices/usage-kb.json");
    }
}

public class MonitorSessionTests
{
    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
                return true;
            Thread.Sleep(5);
        }

        return condition();
    }

    [Fact]
    public void Monitor_Writes_Replay_Compatible_Dump_And_Source_Trace()
    {
        var path = Path.Combine(Path.GetTempPath(), "hidshaper-monitor-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var entries = new List<DumpEntry>
            {
                new(0.0, [1, 2, 3]),
                new(0.02, [4, 5, 6, 7]),
            };
            var traced = new List<byte[]>();
            var log = new List<string>();
            var source = new ReplaySourceDevice(entries, "test replay");
            using var session = new MonitorSession(source, path, data => traced.Add(data), "test-device");
            session.Log += log.Add;
            session.Start();

            Assert.True(WaitUntil(() => session.Finished));
            session.Stop();

            Assert.Equal(2, session.Reports);
            Assert.True(session.DurationSeconds >= 0);
            Assert.Empty(log);

            var dump = DumpFile.Read(path);
            Assert.NotNull(dump.Header);
            Assert.Equal("test-device", dump.Header!.Device);
            Assert.Equal(2, dump.Entries.Count);
            Assert.Equal(new byte[] { 1, 2, 3 }, dump.Entries[0].Data);
            Assert.Equal(new byte[] { 4, 5, 6, 7 }, dump.Entries[1].Data);
            Assert.True(dump.Entries[1].T >= dump.Entries[0].T);

            Assert.Equal(2, traced.Count);
            Assert.Equal(new byte[] { 4, 5, 6, 7 }, traced[1]);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class MonitorValidationTests
{
    [Fact]
    public void Monitor_Rejects_A_Target()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-monitor.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-monitor",
              "from": "spacepilot",
              "to": "spacemouse-pro-wireless",
              "mode": "monitor"
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-monitor.json" && p.Where == "mode" && p.Message.Contains("monitor mode does not use a target"));
    }

    [Fact]
    public void Monitor_Rejects_Button_Rules()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-monitor-rules.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-monitor-rules",
              "from": "spacepilot",
              "mode": "monitor",
              "buttons": { "1": "1" }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-monitor-rules.json" && p.Where == "buttons" && p.Message.Contains("monitor mode does not map buttons"));
    }
}
