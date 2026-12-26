using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Threading;
using HidShaper.Module.SpacePilotLcd.Modules;
using HidShaper.Core.Profiles;

namespace HidShaper.Module.SpacePilotLcd;

/// <summary>
/// Owns the currently selected LCD module, renders it on a UI timer and sends changed
/// pages to the SpacePilot from a background worker, so HID writes never block the UI.
/// </summary>
internal sealed class SpacePilotLcdService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Dispatcher _dispatcher;
    private readonly Thread _worker;
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly object _pendingGate = new();
    private readonly object _senderGate = new();

    private SpacePilotLcdSender? _sender;
    private ISpacePilotLcdModule? _module;
    private LcdBlock? _lcd;
    private volatile bool _active;
    private bool _disposed;
    private DateTime _nextRender = DateTime.MinValue;

    private SpacePilotLcdFrame? _pendingFrame;
    private readonly Stack<SpacePilotLcdFrame> _framePool = new();
    private DateTime _pendingTime;
    private bool _pendingInvalidate;

    public SpacePilotLcdFrame CurrentFrame { get; } = new();

    public string LastStatus { get; private set; } = "";

    public ISpacePilotLcdModule? Module => _module;

    public event Action<SpacePilotLcdFrame>? FrameRendered;
    public event Action? StatusChanged;

    public SpacePilotLcdService()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => OnTick();

        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "spacepilot-lcd-writer",
        };
        _worker.Start();
    }

    public void Configure(LcdBlock? lcd, Func<byte[], string?> send)
    {
        var error = SpacePilotLcdProtocol.Validate(lcd);
        lock (_pendingGate)
        {
            if (_pendingFrame is not null)
            {
                _framePool.Push(_pendingFrame);
                _pendingFrame = null;
            }

            _pendingInvalidate = false;
        }

        lock (_senderGate)
        {
            _lcd = error is null ? lcd : null;
            _sender = error is null && lcd is not null ? new SpacePilotLcdSender(lcd, send) : null;
        }

        _nextRender = DateTime.MinValue;
        if (error is not null)
        {
            _active = false;
            _timer.Stop();
            SetStatus(error);
        }
    }

    public void SetActive(bool active)
    {
        if (!active)
        {
            var wasActive = _active;
            _active = false;
            _timer.Stop();
            if (wasActive)
            {
                var hasTarget = false;
                lock (_senderGate)
                    hasTarget = _sender is not null && _lcd is not null;
                if (hasTarget)
                {
                    CurrentFrame.Clear();
                    FrameRendered?.Invoke(CurrentFrame);
                    QueueFrame(DateTime.Now, invalidate: false);
                }

                SetStatus("Disabled");
            }

            return;
        }

        _active = _lcd is not null;
        _nextRender = DateTime.MinValue;
        if (_active)
        {
            if (_module is not null)
                RenderInternal(DateTime.Now, invalidate: true);
            else
                ScheduleTimer(TimeSpan.FromMilliseconds(1));
        }
        else
        {
            _timer.Stop();
        }
    }

    public void SetModule(ISpacePilotLcdModule? module)
    {
        _module = module;
        _nextRender = DateTime.MinValue;
        if (_active && _lcd is not null && _module is not null)
            RenderInternal(DateTime.Now, invalidate: true);
    }

    public void Invalidate()
    {
        lock (_pendingGate)
            _pendingInvalidate = true;
    }

    public void RequestRender()
    {
        _nextRender = DateTime.MinValue;
        if (_active && _lcd is not null && _module is not null)
            ScheduleTimer(TimeSpan.FromMilliseconds(1));
    }

    public void RenderNow()
    {
        if (!_active || _lcd is null || _module is null)
            return;
        RenderInternal(DateTime.Now, invalidate: true);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _wake.Set();
        _worker.Join(TimeSpan.FromSeconds(1));
        _wake.Dispose();
    }

    private void OnTick()
    {
        if (!_active || _lcd is null || _module is null)
        {
            _timer.Stop();
            return;
        }

        var now = DateTime.Now;
        if (now < _nextRender)
        {
            ScheduleTimer(_nextRender - now);
            return;
        }

        RenderInternal(now, invalidate: false);
    }

    private void RenderInternal(DateTime now, bool invalidate)
    {
        var module = _module;
        if (!_active || _lcd is null || module is null)
            return;

        module.Render(CurrentFrame, now);
        FrameRendered?.Invoke(CurrentFrame);

        _nextRender = DateTime.Now.AddMilliseconds(Math.Max(100, module.IntervalMs));
        ScheduleTimer(_nextRender - DateTime.Now);
        QueueFrame(now, invalidate);
    }

    /// <summary>
    /// Arms the dispatcher timer for a single wake-up at <paramref name="delay"/> instead of
    /// polling every 100 ms, so a hidden window clocks only when the next frame is due.
    /// </summary>
    private void ScheduleTimer(TimeSpan delay)
    {
        if (_disposed || !_active || _lcd is null || _module is null)
            return;
        if (delay < TimeSpan.FromMilliseconds(1))
            delay = TimeSpan.FromMilliseconds(1);
        _timer.Stop();
        _timer.Interval = delay;
        _timer.Start();
    }

    private void QueueFrame(DateTime now, bool invalidate)
    {
        lock (_pendingGate)
        {
            var buffer = _pendingFrame ?? (_framePool.Count > 0 ? _framePool.Pop() : new SpacePilotLcdFrame());
            buffer.CopyFrom(CurrentFrame);
            _pendingFrame = buffer;
            _pendingTime = now;
            if (invalidate)
                _pendingInvalidate = true;
        }

        _wake.Set();
    }

    private void WorkerLoop()
    {
        while (!_disposed)
        {
            _wake.Wait();
            _wake.Reset();

            while (!_disposed)
            {
                SpacePilotLcdFrame? frame;
                DateTime time;
                bool invalidate;
                lock (_pendingGate)
                {
                    if (_pendingFrame is null)
                        break;
                    frame = _pendingFrame;
                    time = _pendingTime;
                    invalidate = _pendingInvalidate;
                    _pendingFrame = null;
                    _pendingInvalidate = false;
                }

                string status;
                lock (_senderGate)
                {
                    if (_sender is null)
                    {
                        status = "LCD is not available";
                    }
                    else
                    {
                        if (invalidate)
                            _sender.Invalidate();
                        var pages = _sender.SendFrame(frame, time);
                        status = _sender.LastError is not null
                            ? "LCD error: " + _sender.LastError
                            : pages > 0
                                ? $"Sent {pages} page(s)"
                                : "No change";
                    }
                }

                if (!_active)
                    status = "Disabled";
                lock (_pendingGate)
                    _framePool.Push(frame!);
                PostStatus(status);
            }
        }
    }

    private void PostStatus(string status)
    {
        if (_dispatcher.HasShutdownStarted)
            return;
        _dispatcher.BeginInvoke(new Action(() => SetStatus(status)));
    }

    private void SetStatus(string status)
    {
        if (status == LastStatus)
            return;
        LastStatus = status;
        StatusChanged?.Invoke();
    }
}
