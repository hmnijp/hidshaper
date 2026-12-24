using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Sources.Interception;
using HidShaper.Core.Sources.RawInput;
using Xunit;

namespace HidShaper.Core.Tests;

public class InterceptionTests
{
    private sealed class FakeBackend : IInterceptionBackend
    {
        private readonly Dictionary<ushort, string> _hardwareIds;
        private readonly Queue<(ushort Device, object Stroke)> _incoming = new();
        private readonly object _gate = new();

        public FakeBackend(Dictionary<ushort, string> hardwareIds) => _hardwareIds = hardwareIds;

        public List<ushort> Filters { get; } = [];
        public List<InterceptionKeyStroke> SentKeys { get; } = [];
        public List<InterceptionMouseStroke> SentMice { get; } = [];
        public int Destroyed { get; private set; }

        public void EnqueueKey(ushort device, InterceptionKeyStroke stroke)
        {
            lock (_gate)
                _incoming.Enqueue((device, stroke));
        }

        public void EnqueueMouse(ushort device, InterceptionMouseStroke stroke)
        {
            lock (_gate)
                _incoming.Enqueue((device, stroke));
        }

        public IntPtr CreateContext() => new(12345);

        public void DestroyContext(IntPtr context) => Destroyed++;

        public IReadOnlyList<ushort> FindDevices(IntPtr context, bool mouse) =>
            _hardwareIds.Keys.Where(id => InterceptionConstants.IsMouseDevice(id) == mouse).ToList();

        public string GetHardwareId(IntPtr context, ushort device) =>
            _hardwareIds.TryGetValue(device, out var id) ? id : "";

        public bool SetFilter(IntPtr context, ushort device, ushort filter)
        {
            Filters.Add(device);
            return true;
        }

        public ushort Wait(IntPtr context, int timeoutMs)
        {
            lock (_gate)
            {
                if (_incoming.Count > 0)
                    return _incoming.Peek().Device;
            }

            Thread.Sleep(1);
            return 0;
        }

        public InterceptionKeyStroke? ReceiveKey(IntPtr context, ushort device)
        {
            lock (_gate)
            {
                if (_incoming.Count > 0 && _incoming.Peek().Stroke is InterceptionKeyStroke stroke)
                {
                    _incoming.Dequeue();
                    return stroke;
                }
            }

            return null;
        }

        public InterceptionMouseStroke? ReceiveMouse(IntPtr context, ushort device)
        {
            lock (_gate)
            {
                if (_incoming.Count > 0 && _incoming.Peek().Stroke is InterceptionMouseStroke stroke)
                {
                    _incoming.Dequeue();
                    return stroke;
                }
            }

            return null;
        }

        public void SendKey(IntPtr context, ushort device, InterceptionKeyStroke stroke) => SentKeys.Add(stroke);

        public void SendMouse(IntPtr context, ushort device, InterceptionMouseStroke stroke) => SentMice.Add(stroke);
    }

    private static HidDeviceInfo Info(ushort usage) => new(
        @"\\?\hid#vid_046d&pid_c52b#test", 0x046D, 0xC52B, 0x0100,
        0x0001, usage, 0, "Logitech", "USB Receiver", "", 8, 0, 0);

    private static List<byte[]> ReadReports(InterceptionSourceDevice source, int expected)
    {
        var result = new List<byte[]>();
        var buffer = new byte[32];
        var deadline = Environment.TickCount64 + 2000;
        while (result.Count < expected && Environment.TickCount64 < deadline)
        {
            if (source.Read(buffer, 100, out var length) == SourceReadResult.Report)
                result.Add(buffer.AsSpan(0, length).ToArray());
        }

        return result;
    }

    [Fact]
    public void Keyboard_Source_Filters_Device_Forwards_Original_And_Emits_Boot_Reports()
    {
        var backend = new FakeBackend(new Dictionary<ushort, string>
        {
            [1] = @"HID\VID_046D&PID_C52B&REV_0100",
            [2] = @"HID\VID_1234&PID_5678&REV_0100",
        });
        backend.EnqueueKey(1, new InterceptionKeyStroke { State = 0, Flags = 0, ScanCode = 0x1E, VKey = 0x41 });
        backend.EnqueueKey(1, new InterceptionKeyStroke { State = 0x0001, Flags = 0, ScanCode = 0x1E, VKey = 0x41 });

        using var source = new InterceptionSourceDevice(Info(0x0006), suppressOriginal: false, backend);
        source.Open();
        var reports = ReadReports(source, 2);

        Assert.Equal(2, reports.Count);
        Assert.Equal(new byte[] { 0, 0, 4, 0, 0, 0, 0, 0 }, reports[0]);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 }, reports[1]);
        Assert.Equal([1], backend.Filters);
        Assert.Equal(2, backend.SentKeys.Count);
        source.Dispose();
        Assert.Equal(1, backend.Destroyed);
    }

    [Fact]
    public void Keyboard_Source_With_SuppressOriginal_Does_Not_Send_Strokes_Back()
    {
        var backend = new FakeBackend(new Dictionary<ushort, string>
        {
            [1] = @"HID\VID_046D&PID_C52B&REV_0100",
        });
        backend.EnqueueKey(1, new InterceptionKeyStroke { State = 0, Flags = 0, ScanCode = 0x1E, VKey = 0x41 });

        using var source = new InterceptionSourceDevice(Info(0x0006), suppressOriginal: true, backend);
        Assert.Contains("suppress original", source.Description);
        source.Open();
        var reports = ReadReports(source, 1);

        Assert.Equal(new byte[] { 0, 0, 4, 0, 0, 0, 0, 0 }, Assert.Single(reports));
        Assert.Empty(backend.SentKeys);
    }

    [Fact]
    public void Mouse_Source_Converts_Interception_Strokes_And_Suppresses_When_Requested()
    {
        var backend = new FakeBackend(new Dictionary<ushort, string>
        {
            [11] = @"HID\VID_046D&PID_C52B&REV_0100",
            [12] = @"HID\VID_9999&PID_0001&REV_0100",
        });
        backend.EnqueueMouse(11, new InterceptionMouseStroke { State = 0x0001, Flags = 0, X = 0, Y = 0 });
        backend.EnqueueMouse(11, new InterceptionMouseStroke { State = 0x0001 | 0x0400, Flags = 0, Rolling = 1, X = 10, Y = -5 });

        using var source = new InterceptionSourceDevice(Info(0x0002), suppressOriginal: false, backend);
        source.Open();
        var reports = ReadReports(source, 2);

        Assert.Equal(2, reports.Count);
        Assert.Equal(new byte[] { 0x01, 0, 0, 0 }, reports[0]);
        Assert.Equal(new byte[] { 0x01, 10, unchecked((byte)-5), 1 }, reports[1]);
        Assert.Equal([11], backend.Filters);
        Assert.Equal(2, backend.SentMice.Count);

        var suppressBackend = new FakeBackend(new Dictionary<ushort, string>
        {
            [11] = @"HID\VID_046D&PID_C52B&REV_0100",
        });
        suppressBackend.EnqueueMouse(11, new InterceptionMouseStroke { State = 0x0001, Flags = 0, X = 0, Y = 0 });
        using var suppressed = new InterceptionSourceDevice(Info(0x0002), suppressOriginal: true, suppressBackend);
        suppressed.Open();
        var suppressedReports = ReadReports(suppressed, 1);
        Assert.Equal(new byte[] { 0x01, 0, 0, 0 }, Assert.Single(suppressedReports));
        Assert.Empty(suppressBackend.SentMice);
    }

    [Fact]
    public void Converter_Combines_State_And_Flags_For_Extended_Keys()
    {
        var input = InterceptionSourceDevice.ToKeyboardInput(new InterceptionKeyStroke
        {
            State = 0x0002, // E0
            Flags = 0x0001, // key up
            ScanCode = 0x48,
            VKey = 0x26,
        });
        Assert.Equal(RawInputFlags.KeyE0 | RawInputFlags.KeyBreak, input.Flags);
        Assert.Equal(0x48, input.ScanCode);
    }

    [Fact]
    public void Validation_Checks_Interception_Source_Blocks()
    {
        using var t = new TempProfiles()
            .Add(
                "devices/interception-ok.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "interception-ok",
                  "source": { "transport": "interception", "usagePage": "0001", "usage": "0006", "suppressOriginal": true }
                }
                """)
            .Add(
                "devices/interception-any.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "interception-any",
                  "source": { "transport": "interception", "usagePage": "0001", "usage": "0006", "any": true }
                }
                """)
            .Add(
                "devices/interception-vendor.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "interception-vendor",
                  "source": { "transport": "interception", "usagePage": "0001", "usage": "0008" }
                }
                """)
            .Add(
                "devices/interception-bad-suppress.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "interception-bad-suppress",
                  "source": { "transport": "rawinput", "usagePage": "0001", "usage": "0006", "suppressOriginal": true }
                }
                """);
        var report = t.Validate();
        Assert.DoesNotContain(report.Problems, p => p.File == "devices/interception-ok.json");
        Assert.Contains(report.Problems, p => p.File == "devices/interception-any.json" && p.Where == "source.any");
        Assert.Contains(report.Problems, p => p.File == "devices/interception-vendor.json" && p.Where == "source.usage" && p.Message.Contains("interception supports"));
        Assert.Contains(report.Problems, p => p.File == "devices/interception-bad-suppress.json" && p.Where == "source.suppressOriginal");
    }

    [Fact]
    public void SourceFactory_Matches_Interception_Source_Blocks()
    {
        var info = Info(0x0006);
        var read = new SourceBlock { Transport = "interception", UsagePage = "0001", Usage = "0006", Vid = "046D", Pid = "C52B" };
        Assert.True(SourceFactory.Matches(read, info));
        Assert.Equal("interception 046D:C52B usage 0001/0006", SourceFactory.Describe(read));
    }
}
