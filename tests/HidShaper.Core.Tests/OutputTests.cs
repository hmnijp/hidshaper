using System.Collections.Concurrent;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.Translation;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

public class OutputTests
{
    private const string SourceDevice = """
        {
          "schemaVersion": 1,
          "appVersion": "0.1.0",
          "id": "test-out-src",
          "label": "Test output source",
          "source": { "any": true },
          "reports": [
            { "id": 1, "kind": "variables", "variables": [ { "name": "x", "offset": 0, "type": "int16le" } ] },
            { "id": 4, "kind": "output", "variables": [ { "name": "mask", "offset": 0, "type": "uint8" } ] },
            {
              "id": 5,
              "kind": "output",
              "variables": [
                { "name": "motor_left", "offset": 0, "type": "uint8" },
                { "name": "motor_right", "offset": 1, "type": "uint8" },
                { "name": "nibble", "offset": 2, "bitOffset": 0, "bits": 4 },
                { "name": "gain", "offset": 3, "type": "int16le" },
                { "name": "wide", "offset": 5, "type": "uint16le" }
              ],
              "keepAlive": { "offset": 1, "bit": 4, "periodMs": 1500 }
            },
            { "id": 6, "kind": "output", "variables": [ { "name": "aux", "offset": 0, "type": "uint8" } ] }
          ]
        }
        """;

    private const string SimpleSourceDevice = """
        {
          "schemaVersion": 1,
          "appVersion": "0.1.0",
          "id": "test-out-simple",
          "label": "Simple output source",
          "source": { "any": true },
          "reports": [
            {
              "id": 5,
              "kind": "output",
              "variables": [
                { "name": "lv", "offset": 0, "type": "uint8" },
                { "name": "rv", "offset": 1, "type": "uint8" }
              ]
            }
          ]
        }
        """;

    private const string ZeroSourceDevice = """
        {
          "schemaVersion": 1,
          "appVersion": "0.1.0",
          "id": "test-out-zero",
          "label": "Unnumbered output source",
          "source": { "any": true },
          "reports": [
            {
              "id": 0,
              "kind": "output",
              "length": 2,
              "variables": [
                { "name": "raw0", "offset": 0, "type": "uint8" },
                { "name": "raw1", "offset": 1, "type": "uint8" }
              ]
            }
          ]
        }
        """;

    private const string TargetDevice = """
        {
          "schemaVersion": 1,
          "appVersion": "0.1.0",
          "id": "test-out-tgt",
          "label": "Test output target",
          "target": {
            "transport": "usbip",
            "vid": "1234",
            "pid": "5679",
            "bcdDevice": "0100",
            "manufacturer": "Test",
            "product": "Test output target",
            "hidReportDescriptor": [
              "05 01 09 04 a1 01 15 00 26 ff 00 75 08 95 07 85 05 09 30 91 02 c0"
            ]
          },
          "reports": [
            { "id": 1, "kind": "variables", "variables": [ { "name": "x", "offset": 0, "type": "int16le" } ] },
            { "id": 4, "kind": "output", "variables": [ { "name": "mask", "offset": 0, "type": "uint8" } ] },
            {
              "id": 5,
              "kind": "output",
              "variables": [
                { "name": "left", "offset": 0, "type": "uint8" },
                { "name": "right", "offset": 1, "type": "int8" },
                { "name": "nib", "offset": 2, "bitOffset": 0, "bits": 4 },
                { "name": "gain", "offset": 3, "type": "int16le" },
                { "name": "wide", "offset": 5, "type": "uint16le" }
              ]
            },
            { "id": 6, "kind": "output", "variables": [ { "name": "aux", "offset": 0, "type": "uint8" } ] }
          ]
        }
        """;

    private const string ZeroTargetDevice = """
        {
          "schemaVersion": 1,
          "appVersion": "0.1.0",
          "id": "test-out-tgt0",
          "label": "Unnumbered output target",
          "target": {
            "transport": "usbip",
            "vid": "1234",
            "pid": "567A",
            "bcdDevice": "0100",
            "manufacturer": "Test",
            "product": "Unnumbered output target",
            "hidReportDescriptor": [
              "05 01 09 04 a1 01 15 00 26 ff 00 75 08 95 02 09 30 91 02 c0"
            ]
          },
          "reports": [
            {
              "id": 0,
              "kind": "output",
              "length": 2,
              "variables": [
                { "name": "z0", "offset": 0, "type": "uint8" },
                { "name": "z1", "offset": 1, "type": "uint8" }
              ]
            }
          ]
        }
        """;

    private static TempProfiles WithDevices() => new TempProfiles()
        .Add("devices/test-out-src.json", SourceDevice)
        .Add("devices/test-out-simple.json", SimpleSourceDevice)
        .Add("devices/test-out-zero.json", ZeroSourceDevice)
        .Add("devices/test-out-tgt.json", TargetDevice)
        .Add("devices/test-out-tgt0.json", ZeroTargetDevice);

    private static Bridge CreateBridge(string profileId, string extra)
    {
        var profileJson = $$"""
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "{{profileId}}",
              "from": "test-out-src",
              "to": "test-out-tgt",
              "mode": "remap",
              "variables": {},
              {{extra}}
            }
            """;
        using var t = WithDevices().Add($"profiles/{profileId}.json", profileJson);
        var catalog = t.Load();
        var validation = ProfileValidator.Validate(catalog);
        Assert.False(validation.HasErrors, string.Join(Environment.NewLine, validation.Problems));
        var bridge = new Bridge(ProfileResolver.Resolve(catalog, profileId));
        bridge.Attach();
        return bridge;
    }

    // Target report 5: left=40, right=-100 (0x9C), nib=5 (high nibble untouched), gain=-1234, wide=0x1234.
    private static readonly byte[] Target5 =
        [40, 0x9C, 0xA5, 0x2E, 0xFB, 0x34, 0x12];

    [Fact]
    public void Multiple_Variables_In_One_Output_Report_Are_Forwarded()
    {
        var bridge = CreateBridge("out-multi", """
            "outputs": {
              "motor_left": { "from": "left", "inputRange": [0, 100], "outputRange": [0, 255] },
              "motor_right": { "from": "right", "inputRange": [-100, 100], "outputRange": [0, 255], "invert": true },
              "nibble": { "from": "nib", "scale": 4 },
              "gain": { "from": "gain", "offset": 10 },
              "wide": { "from": "wide" }
            }
            """);
        var output = new BridgeOutput();

        bridge.SetOutputReport(5, Target5);
        Assert.Equal(Target5, bridge.GetReport(5));
        bridge.Tick(1000, output);

        // left 40 -> 102; right -100 inverted -> 255; nib 5*4 clamps to 15;
        // gain -1234+10 = -1224 (0xFB38); wide 0x1234 unchanged. High nibble of byte 2 is not copied.
        Assert.Equal(3, output.SourceOutputReports.Count);
        Assert.Equal(new byte[] { 0x04, 0x00 }, output.SourceOutputReports[0]);
        Assert.Equal(
            new byte[] { 0x05, 0x66, 0xFF, 0x0F, 0x38, 0xFB, 0x34, 0x12 },
            output.SourceOutputReports[1]);
        output.Clear();

        // Manual override of one variable must not clobber the other fields of the report.
        bridge.SetManualOutput("motor_left", 7, true);
        bridge.Tick(1001, output);
        Assert.Equal(
            new byte[] { 0x05, 0x07, 0xFF, 0x0F, 0x38, 0xFB, 0x34, 0x12 },
            output.SourceOutputReports[1]);
        output.Clear();

        bridge.SetManualOutput("motor_left", 0, false);
        bridge.Tick(1002, output);
        Assert.Equal(
            new byte[] { 0x05, 0x66, 0xFF, 0x0F, 0x38, 0xFB, 0x34, 0x12 },
            output.SourceOutputReports[1]);
    }

    [Fact]
    public void Multiple_Output_Reports_Are_Emitted_In_Order_And_KeepAlive_Only_For_Manual_Report()
    {
        var bridge = CreateBridge("out-reports", """
            "outputs": {
              "mask": { "from": "mask" },
              "motor_left": { "from": "left" },
              "aux": { "from": "aux" }
            }
            """);
        var output = new BridgeOutput();

        var payload5 = new byte[7];
        payload5[0] = 40;
        bridge.SetOutputReport(4, [0x01]);
        bridge.SetOutputReport(5, payload5);
        bridge.SetOutputReport(6, [0x03]);
        bridge.SetManualOutput("motor_left", 7, true);
        bridge.Tick(1000, output);

        // One pending host write emits every source output report, ordered by report id.
        Assert.Equal(3, output.SourceOutputReports.Count);
        Assert.Equal(new byte[] { 0x04, 0x01 }, output.SourceOutputReports[0]);
        Assert.Equal(new byte[] { 0x05, 0x07, 0, 0, 0, 0, 0, 0 }, output.SourceOutputReports[1]);
        Assert.Equal(new byte[] { 0x06, 0x03 }, output.SourceOutputReports[2]);
        output.Clear();

        bridge.Tick(1001, output);
        Assert.Empty(output.SourceOutputReports);

        // Before the keep-alive period nothing is sent.
        bridge.Tick(2499, output);
        Assert.Empty(output.SourceOutputReports);

        // Keep-alive toggles padding bit 4 of byte 1 only in report 5 (report 4 has no keepAlive).
        bridge.Tick(2500, output);
        Assert.Equal(
            new byte[] { 0x05, 0x07, 0x10, 0, 0, 0, 0, 0 },
            Assert.Single(output.SourceOutputReports));
        output.Clear();
        bridge.Tick(4000, output);
        Assert.Equal(
            new byte[] { 0x05, 0x07, 0x00, 0, 0, 0, 0, 0 },
            Assert.Single(output.SourceOutputReports));
        output.Clear();

        // Release restores forwarding for the report and emits all source output reports again.
        bridge.SetManualOutput("motor_left", 0, false);
        bridge.Tick(4010, output);
        Assert.Equal(3, output.SourceOutputReports.Count);
        Assert.Equal(new byte[] { 0x05, 40, 0, 0, 0, 0, 0, 0 }, output.SourceOutputReports[1]);
        output.Clear();

        bridge.Tick(9000, output);
        Assert.Empty(output.SourceOutputReports);

        // A manual variable in a report without keepAlive does not trigger keep-alive.
        bridge.SetManualOutput("mask", 5, true);
        bridge.Tick(9010, output);
        output.Clear();
        bridge.Tick(12000, output);
        Assert.Empty(output.SourceOutputReports);
    }

    [Fact]
    public void Output_Rules_Support_Map_Default_And_Clamping()
    {
        var bridge = CreateBridge("out-map", """
            "outputs": {
              "mask": { "from": "aux", "map": { "1": 10, "2": 300 }, "default": 7 },
              "nibble": { "from": "nib", "scale": 4 }
            }
            """);
        var output = new BridgeOutput();

        bridge.SetOutputReport(5, [0, 0, 0x05, 0, 0, 0, 0]);
        bridge.SetOutputReport(6, [2]);
        bridge.Tick(1000, output);
        Assert.Equal(new byte[] { 0x04, 0xFF }, output.SourceOutputReports[0]); // 300 clamps to uint8
        Assert.Equal(new byte[] { 0x05, 0, 0, 0x0F, 0, 0, 0, 0 }, output.SourceOutputReports[1]); // 5*4=20 clamps to 4 bits
        output.Clear();

        bridge.SetOutputReport(6, [9]);
        bridge.Tick(1001, output);
        Assert.Equal(new byte[] { 0x04, 0x07 }, output.SourceOutputReports[0]); // not in map -> default
        output.Clear();

        bridge.SetOutputReport(6, [1]);
        bridge.Tick(1002, output);
        Assert.Equal(new byte[] { 0x04, 0x0A }, output.SourceOutputReports[0]);
        output.Clear();

        bridge.SetOutputReport(5, [0, 0, 0x02, 0, 0, 0, 0]);
        bridge.Tick(1003, output);
        Assert.Equal(new byte[] { 0x05, 0, 0, 0x08, 0, 0, 0, 0 }, output.SourceOutputReports[1]);
    }

    [Fact]
    public void Unnumbered_Output_Report_Is_Sent_Without_Report_Id_Byte()
    {
        var profileJson = """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "out-zero",
              "from": "test-out-zero",
              "to": "test-out-tgt",
              "mode": "remap",
              "variables": {},
              "outputs": {
                "raw0": { "from": "aux" },
                "raw1": { "from": "mask" }
              }
            }
            """;
        using var t = WithDevices().Add("profiles/out-zero.json", profileJson);
        var catalog = t.Load();
        var validation = ProfileValidator.Validate(catalog);
        Assert.False(validation.HasErrors, string.Join(Environment.NewLine, validation.Problems));
        var bridge = new Bridge(ProfileResolver.Resolve(catalog, "out-zero"));
        bridge.Attach();
        var output = new BridgeOutput();

        bridge.SetOutputReport(4, [0xAB]);
        bridge.SetOutputReport(6, [0x12]);
        bridge.Tick(1000, output);

        Assert.Equal(new byte[] { 0x12, 0xAB }, Assert.Single(output.SourceOutputReports));
    }

    [Theory]
    [InlineData("\"outputs\": { \"mask\": { \"from\": \"aux\", \"scale\": 2, \"inputRange\": [0, 10], \"outputRange\": [0, 20] } }",
        "outputs.mask", "use either 'scale' or 'inputRange'/'outputRange', not both")]
    [InlineData("\"outputs\": { \"mask\": { \"from\": \"aux\", \"outputRange\": [0, 20] } }",
        "outputs.mask", "outputRange requires inputRange")]
    public void Invalid_Output_Rules_Are_Rejected(string extra, string where, string message)
    {
        var profileJson = $$"""
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "out-bad",
              "from": "test-out-src",
              "to": "test-out-tgt",
              "mode": "remap",
              "variables": {},
              {{extra}}
            }
            """;
        using var t = WithDevices().Add("profiles/out-bad.json", profileJson);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/out-bad.json" && p.Where == where && p.Message.Contains(message));
    }

    [Fact]
    public void Outputs_Are_Rejected_In_Monitor_And_Multi_Source_Profiles()
    {
        using var t = WithDevices()
            .Add("profiles/out-monitor.json", """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "out-monitor",
                  "from": "test-out-src",
                  "mode": "monitor",
                  "outputs": { "mask": { "from": "mask" } }
                }
                """)
            .Add("profiles/out-roles.json", """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "out-roles",
                  "from": { "pad": "test-out-src" },
                  "to": "test-out-tgt",
                  "mode": "remap",
                  "variables": {},
                  "outputs": { "mask": { "from": "mask" } }
                }
                """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/out-monitor.json" && p.Where == "outputs" &&
            p.Message.Contains("monitor mode does not use outputs"));
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/out-roles.json" && p.Where == "outputs" &&
            p.Message.Contains("multi-source profiles do not support outputs"));
    }

    [Fact]
    public void VirtualDevice_Forwards_Unnumbered_And_Numbered_Output_Reports()
    {
        using var t = WithDevices();
        var catalog = t.Load();
        var channel = new RecordingChannel();

        // Unnumbered device: control SET_REPORT and interrupt OUT payloads have no report id byte.
        var zeroOutputs = new RecordingOutputs();
        var zeroDevice = new VirtualDevice(
            UsbDescriptorSet.FromDevice(catalog.Devices["test-out-tgt0"].Document),
            zeroOutputs,
            outputReportIds: [0]);
        var setup0 = UsbIpTestFrames.Setup(0x21, 0x09, 0x0200, 0, 2);
        zeroDevice.Submit(UsbIpTestFrames.Submit(1, 0, false, 2, setup0), [0x12, 0xAB], channel);
        Assert.Equal(0, channel.Single().Status);
        channel.Clear();
        zeroDevice.Submit(UsbIpTestFrames.Submit(2, 2, false, 2), [0x12, 0xAB], channel);
        Assert.Equal(0, channel.Single().Status);
        channel.Clear();

        Assert.Equal(2, zeroOutputs.Calls.Count);
        Assert.Equal(0, zeroOutputs.Calls[0].ReportId);
        Assert.Equal(new byte[] { 0x12, 0xAB }, zeroOutputs.Calls[0].Payload);
        Assert.Equal(0, zeroOutputs.Calls[1].ReportId);
        Assert.Equal(new byte[] { 0x12, 0xAB }, zeroOutputs.Calls[1].Payload);

        // Numbered device: report id 5 via control SET_REPORT and interrupt OUT (id prefix stripped).
        var outputs = new RecordingOutputs();
        var device = new VirtualDevice(
            UsbDescriptorSet.FromDevice(catalog.Devices["test-out-tgt"].Document),
            outputs,
            outputReportIds: [4, 5, 6]);
        var setup5 = UsbIpTestFrames.Setup(0x21, 0x09, 0x0205, 0, 2);
        device.Submit(UsbIpTestFrames.Submit(3, 0, false, 2, setup5), [0xAA, 0xBB], channel);
        Assert.Equal(0, channel.Single().Status);
        channel.Clear();
        device.Submit(UsbIpTestFrames.Submit(4, 2, false, 3), [0x05, 0xAA, 0xBB], channel);
        Assert.Equal(0, channel.Single().Status);

        Assert.Equal(2, outputs.Calls.Count);
        Assert.Equal(5, outputs.Calls[0].ReportId);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, outputs.Calls[0].Payload);
        Assert.Equal(5, outputs.Calls[1].ReportId);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, outputs.Calls[1].Payload);
    }

    [Fact]
    public void Hot_Swap_Keeps_Multiple_Manual_Output_Values()
    {
        var profileJson = """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "out-hot",
              "from": "test-out-simple",
              "to": "test-out-tgt",
              "mode": "remap",
              "variables": {},
              "outputs": {
                "lv": { "from": "left", "inputRange": [0, 100], "outputRange": [0, 255] },
                "rv": { "from": "right", "inputRange": [-100, 100], "outputRange": [0, 255], "invert": true }
              }
            }
            """;
        using var t = WithDevices().Add("profiles/out-hot.json", profileJson);
        var catalog = t.Load();
        var validation = ProfileValidator.Validate(catalog);
        Assert.False(validation.HasErrors, string.Join(Environment.NewLine, validation.Problems));
        var profile = ProfileResolver.Resolve(catalog, "out-hot");

        var source = new FakeSource();
        using var session = new BridgeSession(profile, source, "127.0.0.1", 0, intervalMs: 0);
        session.Start();
        var channel = new RecordingChannel();
        session.Device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0,
            UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0)), [], channel);
        channel.Clear();

        var payload = new byte[7];
        payload[0] = 40;
        payload[1] = 0x9C; // right = -100
        var setup = UsbIpTestFrames.Setup(0x21, 0x09, 0x0205, 0, 7);
        session.Device.Submit(UsbIpTestFrames.Submit(2, 0, false, 7, setup), payload, channel);
        Assert.True(WaitUntil(() => source.Outputs.Count >= 1 && source.Outputs[^1].SequenceEqual(new byte[] { 0x05, 0x66, 0xFF })));
        var baseline = source.Outputs.Count;

        session.SetManualOutput("lv", 7, true);
        session.SetManualOutput("rv", 3, true);
        Assert.True(WaitUntil(() => source.Outputs.Count >= baseline + 1 && source.Outputs[^1].SequenceEqual(new byte[] { 0x05, 0x07, 0x03 })));
        baseline = source.Outputs.Count;

        // Hot-swap with the same profile id: manual output values must survive.
        session.UpdateProfile(profile);
        session.Device.Submit(UsbIpTestFrames.Submit(3, 0, false, 7, setup), payload, channel);
        Assert.True(WaitUntil(() => source.Outputs.Count >= baseline + 1 && source.Outputs[^1].SequenceEqual(new byte[] { 0x05, 0x07, 0x03 })));
        baseline = source.Outputs.Count;

        session.SetManualOutput("lv", 0, false);
        Assert.True(WaitUntil(() => source.Outputs.Count >= baseline + 1 && source.Outputs[^1].SequenceEqual(new byte[] { 0x05, 0x66, 0x03 })));
        baseline = source.Outputs.Count;

        session.SetManualOutput("rv", 0, false);
        Assert.True(WaitUntil(() => source.Outputs.Count >= baseline + 1 && source.Outputs[^1].SequenceEqual(new byte[] { 0x05, 0x66, 0xFF })));
        session.Stop();
    }

    private static bool WaitUntil(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 2000;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
                return true;
            Thread.Sleep(5);
        }

        return condition();
    }

    private sealed class RecordingOutputs : IFeatureReports, IOutputReports
    {
        private readonly object _gate = new();
        private readonly List<(int ReportId, byte[] Payload)> _calls = [];

        public IReadOnlyList<(int ReportId, byte[] Payload)> Calls
        {
            get
            {
                lock (_gate)
                    return [.. _calls];
            }
        }

        public byte[]? GetReport(int reportId) => null;

        public byte[]? GetFeatureReport(int reportId) => null;

        public void SetFeature(int reportId, ReadOnlySpan<byte> payload)
        {
        }

        public void SetOutputReport(int reportId, ReadOnlySpan<byte> payload)
        {
            lock (_gate)
                _calls.Add((reportId, payload.ToArray()));
        }
    }

    private sealed class FakeSource : ISourceDevice
    {
        private readonly BlockingCollection<byte[]> _reports = new();
        private readonly object _gate = new();
        private readonly List<byte[]> _outputs = [];

        public string Description => "fake";

        public void Open()
        {
        }

        public SourceReadResult Read(Span<byte> buffer, int timeoutMs, out int length)
        {
            length = 0;
            try
            {
                if (!_reports.TryTake(out var report, timeoutMs))
                    return SourceReadResult.End;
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
            lock (_gate)
                _outputs.Add(report.ToArray());
        }

        public IReadOnlyList<byte[]> Outputs
        {
            get
            {
                lock (_gate)
                    return [.. _outputs];
            }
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
    }
}
