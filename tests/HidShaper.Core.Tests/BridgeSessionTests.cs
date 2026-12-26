using System.Collections.Concurrent;
using System.Text.Json;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

public class BridgeSessionTests
{
    private sealed class QueueSource : ISourceDevice
    {
        private readonly BlockingCollection<byte[]> _reports = new();
        private readonly object _outputGate = new();
        private readonly List<byte[]> _outputs = [];
        private readonly List<byte[]> _featureOutputs = [];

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
            if (FailOutputs)
                throw new IOException("output failed");
            lock (_outputGate)
                _outputs.Add(report.ToArray());
        }

        public IReadOnlyList<byte[]> Outputs
        {
            get
            {
                lock (_outputGate)
                    return [.. _outputs];
            }
        }

        public void WriteFeature(ReadOnlySpan<byte> report)
        {
            lock (_outputGate)
                _featureOutputs.Add(report.ToArray());
        }

        public IReadOnlyList<byte[]> FeatureOutputs
        {
            get
            {
                lock (_outputGate)
                    return [.. _featureOutputs];
            }
        }

        public bool FailOutputs { get; set; }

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

    [Fact]
    public void Source_Reports_Travel_Through_Bridge_To_A_Parked_Urb_And_The_Trace()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-pro-wireless");
        var source = new QueueSource();
        using var trace = new StringWriter();
        using var session = new BridgeSession(profile, source, "127.0.0.1", 0, intervalMs: 0, trace: trace);

        var channel = new RecordingChannel();
        session.Device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0,
            UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0)), [], channel);
        Assert.True(session.Device.Enabled);
        channel.Clear();

        session.Start();
        Assert.True(session.TimerActive);
        Assert.NotEqual(0, session.Port);

        // Attach emits initial zero reports for the target layout; let them queue, then drain them.
        var zeroDeadline = Environment.TickCount64 + 2000;
        while (session.Device.PendingCount < 2 && Environment.TickCount64 < zeroDeadline)
            Thread.Sleep(5);
        var zeroCount = session.Device.PendingCount;
        Assert.True(zeroCount >= 2);
        for (var i = 0; i < zeroCount; i++)
            session.Device.Submit(UsbIpTestFrames.Submit((uint)(2 + i), 1, true, 64), [], channel);
        Assert.Equal(zeroCount, channel.Count);
        foreach (var chunk in channel.Chunks)
            Assert.Equal(0x00, UrbReply.Parse(chunk).Data[1]);
        Assert.Equal(0, session.Device.WaiterCount);
        channel.Clear();

        session.Device.Submit(UsbIpTestFrames.Submit(5, 1, true, 64), [], channel);
        channel.Clear();

        source.Enqueue([0x01, 0x64, 0x00, 0xCE, 0xFF, 0x00, 0x00]); // tx = 100
        source.Enqueue([0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]); // rotation = 0

        var deadline = Environment.TickCount64 + 2000;
        while (channel.Count == 0 && Environment.TickCount64 < deadline)
            Thread.Sleep(5);
        Assert.Equal(1, channel.Count);

        var reply = channel.Single();
        Assert.Equal(5u, reply.Sequence);
        Assert.Equal(UsbIpProtocol.StatusOk, reply.Status);
        Assert.Equal(0x64, reply.Data[1]); // merged report 1: tx = 100

        session.Stop();
        Assert.True(session.Finished);
        Assert.True(session.DurationSeconds > 0);

        var lines = trace.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(lines);
        var parts = lines[^1].Trim().Split(' ');
        Assert.Equal(3, parts.Length);
        Assert.Equal(Convert.ToHexString(reply.Data).ToLowerInvariant(), parts[2]);
    }

    [Fact]
    public void Host_Led_Reports_Are_Forwarded_To_The_Source()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-enterprise");
        var source = new QueueSource();
        using var session = new BridgeSession(profile, source, "127.0.0.1", 0, intervalMs: 0);
        var notices = new ConcurrentQueue<string>();
        session.Log += notices.Enqueue;
        session.Start();

        var channel = new RecordingChannel();
        session.Device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0,
            UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0)), [], channel);
        channel.Clear();

        // Control SET_REPORT(Output, report 4) with payload [mask].
        session.Device.Submit(UsbIpTestFrames.Submit(2, 0, false, 1,
            UsbIpTestFrames.Setup(0x21, 0x09, 0x0204, 0, 1)), [0x01], channel);
        Assert.True(WaitUntil(() => source.Outputs.Count >= 1));
        Assert.Equal(new byte[] { 0x04, 0x01 }, source.Outputs[0]);

        // Interrupt OUT with the report id prefix, then the same mask again.
        session.Device.Submit(UsbIpTestFrames.Submit(3, 2, false, 2), [0x04, 0x02], channel);
        Assert.True(WaitUntil(() => source.Outputs.Count >= 2));
        Assert.Equal(new byte[] { 0x04, 0x02 }, source.Outputs[1]);

        session.Device.Submit(UsbIpTestFrames.Submit(4, 2, false, 2), [0x04, 0x02], channel);
        Assert.True(WaitUntil(() => source.Outputs.Count >= 3));
        Assert.Equal(new byte[] { 0x04, 0x02 }, source.Outputs[2]);

        session.Stop();
        Assert.Contains(notices, line => line.Contains("wrote output 0402"));
    }

    [Fact]
    public void Led_Write_Failure_Does_Not_Stop_The_Session()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-pro-wireless");
        var source = new QueueSource { FailOutputs = true };
        using var session = new BridgeSession(profile, source, "127.0.0.1", 0, intervalMs: 0);
        var notices = new ConcurrentQueue<string>();
        session.Log += notices.Enqueue;
        session.Start();

        var channel = new RecordingChannel();
        session.Device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0,
            UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0)), [], channel);
        channel.Clear();
        session.Device.Submit(UsbIpTestFrames.Submit(2, 0, false, 1,
            UsbIpTestFrames.Setup(0x21, 0x09, 0x0204, 0, 1)), [0x01], channel);

        Assert.True(WaitUntil(() => notices.Any(line => line.Contains("source LED write failed"))));
        Assert.False(session.Finished);
        session.Stop();
    }

    [Fact]
    public void Host_Feature_Reports_Are_Forwarded_To_The_Source()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-enterprise");
        var source = new QueueSource();
        using var session = new BridgeSession(profile, source, "127.0.0.1", 0, intervalMs: 0);
        var notices = new ConcurrentQueue<string>();
        session.Log += notices.Enqueue;
        session.Start();

        var channel = new RecordingChannel();
        session.Device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0,
            UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0)), [], channel);
        channel.Clear();

        session.Device.Submit(UsbIpTestFrames.Submit(2, 0, false, 2,
            UsbIpTestFrames.Setup(0x21, 0x09, 0x0311, 0, 2)), [0x11, 0x64], channel);
        Assert.True(WaitUntil(() => source.FeatureOutputs.Count >= 1));
        Assert.Equal(new byte[] { 0x11, 0x3F }, source.FeatureOutputs[0]);

        session.Device.Submit(UsbIpTestFrames.Submit(3, 0, false, 2,
            UsbIpTestFrames.Setup(0x21, 0x09, 0x0310, 0, 2)), [0x10, 0x02], channel);
        Assert.True(WaitUntil(() => source.FeatureOutputs.Count >= 2));
        Assert.Equal(new byte[] { 0x10, 0x02 }, source.FeatureOutputs[1]);

        session.Stop();
        Assert.Contains(notices, line => line.Contains("wrote 113f to source"));
    }

    [Fact]
    public void Source_Reports_Are_Passed_To_The_SourceTrace_Callback()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-pro-wireless");
        var source = new QueueSource();
        var seen = new ConcurrentQueue<byte[]>();
        using var session = new BridgeSession(
            profile,
            source,
            "127.0.0.1",
            0,
            intervalMs: 0,
            sourceTrace: data => seen.Enqueue(data));
        session.Start();
        source.Enqueue([0x03, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00]);

        Assert.True(WaitUntil(() => seen.Count >= 1));
        Assert.Equal(new byte[] { 0x03, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00 }, seen.First());
        session.Stop();
    }

    [Fact]
    public void Manual_Setting_Is_Sent_Directly_And_Suppresses_Bridged_Feature()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-enterprise");
        var source = new QueueSource();
        using var session = new BridgeSession(profile, source, "127.0.0.1", 0, intervalMs: 0);
        session.Start();

        var channel = new RecordingChannel();
        session.Device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0,
            UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0)), [], channel);
        channel.Clear();

        session.SetManualSetting("brightness", "value", 20, enabled: true);
        Assert.True(session.SendSourceFeature([0x11, 20]));
        Assert.Equal(new byte[] { 0x11, 20 }, source.FeatureOutputs[0]);

        session.SetManualOutput("mask", 0x0F, true);
        Assert.True(session.SendSourceOutput([0x04, 0x0F]));
        Assert.Equal(new byte[] { 0x04, 0x0F }, source.Outputs[0]);

        // 3DxWare brightness write must not reach the source while the field is manual.
        session.Device.Submit(UsbIpTestFrames.Submit(2, 0, false, 2,
            UsbIpTestFrames.Setup(0x21, 0x09, 0x0311, 0, 2)), [0x11, 0x64], channel);
        Thread.Sleep(100);
        Assert.Single(source.FeatureOutputs);

        session.SetManualSetting("brightness", "value", 0, enabled: false);
        session.Device.Submit(UsbIpTestFrames.Submit(3, 0, false, 2,
            UsbIpTestFrames.Setup(0x21, 0x09, 0x0311, 0, 2)), [0x11, 0x32], channel);
        Assert.True(WaitUntil(() => source.FeatureOutputs.Count >= 2));
        Assert.Equal(new byte[] { 0x11, 0x20 }, source.FeatureOutputs[1]);
        session.Stop();
    }

    [Fact]
    public void Source_End_Finishes_The_Loop_Without_Stop()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-pro-wireless");
        var source = new QueueSource();
        using var session = new BridgeSession(profile, source, "127.0.0.1", 0, intervalMs: 0);
        session.Start();
        source.Dispose();
        Assert.True(WaitUntil(() => session.Finished));
        Assert.True(session.DurationSeconds > 0);
    }

    [Fact]
    public void UpdateProfile_Hot_Swaps_The_Bridge_And_Keeps_The_Session_Running()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-enterprise");
        var source = new QueueSource();
        using var session = new BridgeSession(profile, source, "127.0.0.1", 0, intervalMs: 0);
        session.Start();

        var channel = new RecordingChannel();
        session.Device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0,
            UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0)), [], channel);
        Assert.True(session.Device.Enabled);
        channel.Clear();

        session.SetManualSetting("brightness", "value", 20, enabled: true);
        session.SetManualOutput("mask", 0x0F, true);

        var updated = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-to-spacemouse-enterprise", new Dictionary<string, JsonElement>
        {
            ["long-press-ms"] = JsonSerializer.SerializeToElement(700.0),
            ["report-interval-ms"] = JsonSerializer.SerializeToElement(4.0),
        });
        session.UpdateProfile(updated);

        Assert.Equal(700, session.Profile.Timing.LongPressMs);
        Assert.Equal(4, session.Profile.Timing.ReportIntervalMs);
        Assert.False(session.Finished);

        // The source still routes reports through the swapped bridge.
        session.Device.Submit(UsbIpTestFrames.Submit(2, 1, true, 64), [], channel);
        source.Enqueue([0x03, 1, 0, 0, 0, 0, 0]);
        Assert.True(WaitUntil(() => channel.Chunks.Count > 0));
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
}
