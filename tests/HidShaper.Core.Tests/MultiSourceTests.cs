using System.Collections.Concurrent;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.Translation;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

public class MultiSourceTests
{
    private static Bridge CreateBridge(ResolvedProfile profile)
    {
        var bridge = new Bridge(profile);
        bridge.Attach();
        return bridge;
    }

    private static byte[]? Report(BridgeOutput output, int reportId) =>
        output.Reports.FirstOrDefault(r => r.Length > 0 && r[0] == reportId);

    private static byte[] Keyboard(byte modifiers, params byte[] keys)
    {
        var report = new byte[8];
        report[0] = modifiers;
        for (var i = 0; i < keys.Length && i < 6; i++)
            report[2 + i] = keys[i];
        return report;
    }

    [Fact]
    public void Resolves_Role_Map_And_Qualified_Rules()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "mouse-keyboard-to-spacemouse-pro-wireless");
        Assert.Equal(BridgeMode.Remap, profile.Mode);
        Assert.True(profile.UsesRolePrefixes);
        Assert.True(profile.IsMultiSource);
        Assert.Equal(2, profile.SourceRoles.Count);
        Assert.Equal("mouse", profile.SourceRoles[0].Role);
        Assert.Equal("generic-mouse", profile.SourceRoles[0].Entry.Id);
        Assert.Equal("mouse:", profile.SourceRoles[0].Prefix);
        Assert.Equal("keyboard", profile.SourceRoles[1].Role);
        Assert.Equal("generic-keyboard", profile.SourceRoles[1].Entry.Id);

        Assert.Equal(2, profile.Axes.Count);
        Assert.Equal("mouse:x", profile.Axes.Single(a => a.To == "tx").From);
        Assert.Equal("mouse:y", profile.Axes.Single(a => a.To == "ty").From);
        Assert.Equal("fit", profile.Buttons["mouse:left"]);
        Assert.Equal("rotate", profile.Buttons["keyboard:key:space"]);
        Assert.Empty(profile.Outputs);
        Assert.Empty(profile.Features);
        Assert.Equal(140, profile.Timing.RelativeDecayMs);
    }

    [Fact]
    public void Mouse_And_Keyboard_Reports_Route_By_Role_To_SpaceMouse()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "mouse-keyboard-to-spacemouse-pro-wireless");
        var bridge = CreateBridge(profile);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        Assert.Equal(2, output.Reports.Count);
        output.Clear();

        // Mouse left button -> fit (bit 1); X delta 10 -> tx = 10.
        bridge.SourceReport("mouse", [0x01, 10, 0, 0], 1, output);
        bridge.Tick(1, output);

        var axes = Report(output, 1);
        Assert.NotNull(axes);
        Assert.Equal(new byte[] { 0x01, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, axes);

        var buttons = Report(output, 3);
        Assert.NotNull(buttons);
        Assert.Equal(new byte[] { 0x03, 0x02, 0x00, 0x00, 0x00 }, buttons);
        output.Clear();

        // Mouse right -> menu (bit 0); left is released.
        bridge.SourceReport("mouse", [0x02, 0, 0, 0], 2, output);
        bridge.Tick(2, output);
        var released = Report(output, 3);
        Assert.NotNull(released);
        Assert.Equal(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 }, released);
        output.Clear();

        bridge.SourceReport("mouse", [0x00, 0, 0, 0], 2.5, output);
        bridge.Tick(2.5, output);
        output.Clear();

        // Keyboard Space -> rotate (bit 26 = 0x04000000).
        bridge.SourceReport("keyboard", Keyboard(0, 0x2C), 3, output);
        bridge.Tick(3, output);
        buttons = Report(output, 3);
        Assert.NotNull(buttons);
        Assert.Equal(new byte[] { 0x03, 0x00, 0x00, 0x00, 0x04 }, buttons);
        output.Clear();

        // Keyboard Ctrl modifier -> spacemouse-pro-wireless ctrl (bit 25 = 0x02000000), Space released.
        bridge.SourceReport("keyboard", Keyboard(0x01), 4, output);
        bridge.Tick(4, output);
        buttons = Report(output, 3);
        Assert.NotNull(buttons);
        Assert.Equal(new byte[] { 0x03, 0x00, 0x00, 0x00, 0x02 }, buttons);
    }

    [Fact]
    public void Relative_Mouse_Axes_Decay_Back_To_Zero()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "mouse-keyboard-to-spacemouse-pro-wireless");
        var bridge = CreateBridge(profile);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport("mouse", [0x00, 10, 0, 0], 100, output);
        bridge.Tick(100, output);
        Assert.Equal(new byte[] { 0x01, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Report(output, 1));
        output.Clear();

        // Decay is emitted no faster than timing.reportIntervalMs (8 ms), but reduces the value.
        bridge.Tick(108, output);
        var decayed = Report(output, 1);
        Assert.NotNull(decayed);
        var value = (short)(decayed![1] | (decayed[2] << 8));
        Assert.InRange(value, 1, 9);
        output.Clear();

        // Long idle time drives the axis fully to zero; no report is sent afterwards.
        bridge.Tick(1000, output);
        Assert.Equal(new byte[] { 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Report(output, 1));
        output.Clear();
        bridge.Tick(1001, output);
        Assert.Empty(output.Reports);
    }

    [Fact]
    public void Multi_Source_Validation_Requires_Prefixed_Source_Names()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-roles-keys.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-roles-keys",
              "from": { "mouse": "generic-mouse", "keyboard": "generic-keyboard" },
              "to": "spacemouse-pro-wireless",
              "mode": "remap",
              "buttons": { "key:space": "fit" }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-roles-keys.json" && p.Where == "buttons.key:space" &&
            p.Message.Contains("must be prefixed with '<role>:'"));
    }

    [Fact]
    public void Multi_Source_Validation_Rejects_Implicit_Or_Legacy_Modes()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-roles-mode.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-roles-mode",
              "from": { "mouse": "generic-mouse", "keyboard": "generic-keyboard" },
              "to": "spacemouse-pro-wireless",
              "mode": "merge"
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-roles-mode.json" && p.Where == "mode" &&
            p.Message.Contains("multi-source profiles support only remap mode"));
    }

    [Fact]
    public void Multi_Source_Axes_Require_Role_Prefix_And_Existing_Axis()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-roles-axes.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-roles-axes",
              "from": { "mouse": "generic-mouse", "keyboard": "generic-keyboard" },
              "to": "spacemouse-pro-wireless",
              "mode": "remap",
              "variables": {
                "tx": { "from": "x" },
                "ty": { "from": "mouse:nope" }
              }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-roles-axes.json" && p.Where == "variables.tx" &&
            p.Message.Contains("must be prefixed with '<role>:'"));
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-roles-axes.json" && p.Where == "variables.ty" &&
            p.Message.Contains("has no variable 'nope'"));
    }

    [Fact]
    public void Auto_Mode_With_Role_Map_Is_Remap()
    {
        using var t = new TempProfiles().Add(
            "profiles/roles-auto.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "roles-auto",
              "from": { "mouse": "generic-mouse", "keyboard": "generic-keyboard" },
              "to": "spacemouse-pro-wireless",
              "buttons": { "mouse:left": "fit" }
            }
            """);
        var profile = ProfileResolver.Resolve(t.Load(), "roles-auto");
        Assert.Equal(BridgeMode.Remap, profile.Mode);
        Assert.Equal("fit", profile.Buttons["mouse:left"]);
        Assert.Empty(profile.Axes);
    }

    private sealed class QueueSource : ISourceDevice
    {
        private readonly BlockingCollection<byte[]> _reports = new();

        public string Description => "queue";

        public void Open()
        {
        }

        public SourceReadResult Read(Span<byte> buffer, int timeoutMs, out int length)
        {
            length = 0;
            try
            {
                if (!_reports.TryTake(out var report, timeoutMs))
                    return SourceReadResult.Timeout;
                length = Math.Min(report.Length, buffer.Length);
                report.AsSpan(0, length).CopyTo(buffer);
                return SourceReadResult.Report;
            }
            catch (InvalidOperationException)
            {
                return SourceReadResult.End;
            }
        }

        public void WriteOutput(ReadOnlySpan<byte> report)
        {
        }

        public void WriteFeature(ReadOnlySpan<byte> report)
        {
        }

        public void Dispose()
        {
            try
            {
                _reports.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Enqueue(byte[] report) => _reports.Add(report);
    }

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
    public void BridgeSession_Reads_Two_Role_Sources_And_Routes_Them_To_The_Target()
    {
        using var t = new TempProfiles().Replace(
            "profiles/mouse-keyboard-to-spacemouse-pro-wireless.json",
            "\"relativeDecayMs\": 140",
            "\"relativeDecayMs\": 0");
        var profile = ProfileResolver.Resolve(t.Load(), "mouse-keyboard-to-spacemouse-pro-wireless");
        var mouse = new QueueSource();
        var keyboard = new QueueSource();
        using var session = new BridgeSession(
            profile,
            [("mouse", mouse), ("keyboard", keyboard)],
            "127.0.0.1",
            0,
            intervalMs: 0);

        var channel = new RecordingChannel();
        session.Device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0,
            UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0)), [], channel);
        Assert.True(session.Device.Enabled);
        channel.Clear();

        session.Start();
        Assert.True(WaitUntil(() => session.Device.PendingCount >= 2));

        // Drain the two initial zero reports (axes report 1 and buttons report 3).
        session.Device.Submit(UsbIpTestFrames.Submit(2, 1, true, 64), [], channel);
        session.Device.Submit(UsbIpTestFrames.Submit(3, 1, true, 64), [], channel);
        Assert.Equal(2, channel.Count);
        channel.Clear();

        // Park several URBs, then feed one report from each role source.
        for (uint seq = 4; seq < 8; seq++)
            session.Device.Submit(UsbIpTestFrames.Submit(seq, 1, true, 64), [], channel);
        mouse.Enqueue([0x01, 10, 0, 0]);
        keyboard.Enqueue(Keyboard(0, 0x2C));

        Assert.True(WaitUntil(() => channel.Chunks
            .Select(c => UrbReply.Parse(c).Data)
            .Any(d => d.Length > 0 && d[0] == 3 && (d[4] & 0x04) != 0)));
        var reports = channel.Chunks.Select(c => UrbReply.Parse(c).Data).ToList();
        var buttons = reports.Last(d => d.Length > 0 && d[0] == 3);
        // mouse:left -> fit (bit 1) and keyboard:space -> rotate (bit 26).
        Assert.Equal(new byte[] { 0x03, 0x02, 0x00, 0x00, 0x04 }, buttons);
        Assert.Contains(reports, d => d.Length > 0 && d[0] == 1 && d[1] == 10);

        session.Stop();
        Assert.True(session.Finished);
    }
}
