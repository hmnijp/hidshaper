using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using Xunit;

namespace HidShaper.Core.Tests;

public class DumpFileTests
{
    [Fact]
    public void Roundtrip_Header_And_Reports()
    {
        var path = Path.Combine(Path.GetTempPath(), "hidshaper-dump-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var start = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.FromHours(3));
            using (var writer = new StreamWriter(path))
            {
                writer.WriteLine(DumpFile.FormatHeader("spacepilot", start));
                writer.WriteLine(DumpFile.FormatReport(0.0, [1, 0, 0, 0, 0, 0, 0]));
                writer.WriteLine(DumpFile.FormatReport(1.5, [3, 1, 0, 0, 0]));
            }

            var content = DumpFile.Read(path);
            Assert.NotNull(content.Header);
            Assert.Equal("spacepilot", content.Header!.Device);
            Assert.Equal(start, content.Header.Start);
            Assert.Equal(2, content.Entries.Count);
            Assert.Equal(0.0, content.Entries[0].T, 6);
            Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0 }, content.Entries[0].Data);
            Assert.Equal(1.5, content.Entries[1].T, 6);
            Assert.Equal(new byte[] { 3, 1, 0, 0, 0 }, content.Entries[1].Data);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Header_Is_Optional()
    {
        var path = Path.Combine(Path.GetTempPath(), "hidshaper-dump-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            File.WriteAllText(path, "{\"t\":0.25,\"data\":\"0102\"}\n");
            var content = DumpFile.Read(path);
            Assert.Null(content.Header);
            Assert.Single(content.Entries);
            Assert.Equal(0.25, content.Entries[0].T, 6);
            Assert.Equal(new byte[] { 1, 2 }, content.Entries[0].Data);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Bad_Line_Reports_Line_Number()
    {
        var path = Path.Combine(Path.GetTempPath(), "hidshaper-dump-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            File.WriteAllText(path, "{\"t\":0.1,\"data\":\"01\"}\nnot json\n");
            var ex = Assert.Throws<FormatException>(() => DumpFile.Read(path));
            Assert.Contains(":2:", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class ReplaySourceTests
{
    [Fact]
    public void Replays_Entries_Then_Ends()
    {
        var entries = new List<DumpEntry>
        {
            new(0.0, [1, 2, 3]),
            new(0.01, [4, 5]),
            new(0.02, [6]),
        };
        using var source = new ReplaySourceDevice(entries, "test");
        source.Open();

        var buffer = new byte[8];
        Assert.Equal(SourceReadResult.Report, source.Read(buffer, 1000, out var len));
        Assert.Equal(3, len);
        Assert.Equal(new byte[] { 1, 2, 3 }, buffer[..len]);

        Assert.Equal(SourceReadResult.Report, source.Read(buffer, 1000, out len));
        Assert.Equal(2, len);
        Assert.Equal(new byte[] { 4, 5 }, buffer[..len]);

        Assert.Equal(SourceReadResult.Report, source.Read(buffer, 1000, out len));
        Assert.Equal(1, len);

        Assert.Equal(SourceReadResult.End, source.Read(buffer, 1000, out len));
    }

    [Fact]
    public void Returns_Timeout_When_Next_Report_Is_Not_Due()
    {
        var entries = new List<DumpEntry>
        {
            new(0.0, [1]),
            new(0.5, [2]),
        };
        using var source = new ReplaySourceDevice(entries, "test");
        source.Open();

        var buffer = new byte[8];
        Assert.Equal(SourceReadResult.Report, source.Read(buffer, 100, out _));
        Assert.Equal(SourceReadResult.Timeout, source.Read(buffer, 10, out var len));
        Assert.Equal(0, len);
    }

    [Fact]
    public void Truncates_To_Buffer_Size()
    {
        var entries = new List<DumpEntry> { new(0.0, [1, 2, 3, 4, 5]) };
        using var source = new ReplaySourceDevice(entries, "test");
        source.Open();

        var buffer = new byte[3];
        Assert.Equal(SourceReadResult.Report, source.Read(buffer, 100, out var len));
        Assert.Equal(3, len);
        Assert.Equal(new byte[] { 1, 2, 3 }, buffer);
    }
}

public class SourceFactoryTests
{
    private static readonly ProfileCatalog Catalog = LoadCatalog();

    private static ProfileCatalog LoadCatalog()
    {
        var root = ProfileLocator.FindDefault();
        Assert.NotNull(root);
        return ProfileLoader.Load(root!);
    }

    [Fact]
    public void Device_Without_Source_Cannot_Be_Source()
    {
        var target = Catalog.Devices["spacemouse-pro-wireless"].Document;
        var ex = Assert.Throws<ProfileException>(() => SourceFactory.FindHid(target));
        Assert.Contains("no 'source' block", ex.Message);
    }

    [Fact]
    public void Matches_Checks_Vid_Pid_And_Usage()
    {
        var read = new SourceBlock { Vid = "046D", Pid = "C625", UsagePage = "0001", Usage = "0008", Interface = 0 };
        var info = new HidDeviceInfo("\\\\?\\hid#test", 0x046D, 0xC625, 0x0100, 0x0001, 0x0008, 0, "Logitech", "SpacePilot", "", 9, 0, 0);
        Assert.True(SourceFactory.Matches(read, info));

        Assert.False(SourceFactory.Matches(read, info with { Usage = 0x0006 }));
        Assert.False(SourceFactory.Matches(read, info with { UsagePage = 0x000C }));
        Assert.False(SourceFactory.Matches(read, info with { VendorId = 0x256F }));
        Assert.False(SourceFactory.Matches(read, info with { InterfaceNumber = 1 }));
        var otherPid = new SourceBlock { Vid = "046D", Pid = "C629", UsagePage = "0001", Usage = "0008", Interface = 0 };
        Assert.False(SourceFactory.Matches(otherPid, info));
    }

    [Fact]
    public void Enumerate_Finds_SpacePilot_Collection_When_Present()
    {
        var all = HidEnumerator.Enumerate();
        Assert.All(all, d => Assert.StartsWith("\\\\?\\", d.DevicePath, StringComparison.Ordinal));

        // Hardware-dependent sanity check: only runs when a SpacePilot is plugged in.
        var spacepilot = all.FirstOrDefault(d => d.VendorId == 0x046D && d.ProductId == 0xC625 && d.UsagePage == 0x0001 && d.Usage == 0x0008);
        if (spacepilot is not null)
        {
            Assert.Equal(0, spacepilot.InterfaceNumber);
            Assert.True(spacepilot.InputReportLength > 0);
            Assert.Equal("SpacePilot", spacepilot.Product);
        }
    }
}
