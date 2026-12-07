using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace LexBrowser.Core;

public sealed class DownloadPowerAssertionCoordinator
{
    public const uint EsContinuous = 0x80000000u;
    public const uint EsSystemRequired = 0x00000001u;
    public const uint EsActiveDownloadMask = EsContinuous | EsSystemRequired;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private readonly object _sync = new();
    private readonly Func<uint, uint> _setExecutionState;
    private readonly Action<Action> _marshalToThread;
    private bool _desiredHold;
    private bool _appliedHold;

    public static DownloadPowerAssertionCoordinator Instance { get; } = new();

    public DownloadPowerAssertionCoordinator(
        Func<uint, uint>? setExecutionState = null,
        Action<Action>? marshalToThread = null)
    {
        _setExecutionState = setExecutionState ?? NativeSetExecutionState;
        _marshalToThread = marshalToThread ?? DispatchToUiThread;
    }

    public bool IsWakeLockHeld
    {
        get
        {
            lock (_sync)
                return _desiredHold;
        }
    }

    public void Update(int inProgressCount, bool enabled)
    {
        bool shouldHold = enabled && inProgressCount > 0;
        bool needsApply;
        lock (_sync)
        {
            _desiredHold = shouldHold;
            needsApply = _desiredHold != _appliedHold;
        }

        if (!needsApply)
            return;

        try
        {
            _marshalToThread(ApplyDesiredStateOnOwnerThread);
        }
        catch
        {
            ApplyDesiredStateOnOwnerThread();
        }
    }

    public void Release()
    {
        Update(0, enabled: false);
    }

    private void ApplyDesiredStateOnOwnerThread()
    {
        uint flagsToApply;
        lock (_sync)
        {
            if (_desiredHold == _appliedHold)
                return;
            _appliedHold = _desiredHold;
            flagsToApply = _appliedHold ? EsActiveDownloadMask : EsContinuous;
        }

        try
        {
            _setExecutionState(flagsToApply);
        }
        catch { }
    }

    private static uint NativeSetExecutionState(uint esFlags)
    {
        try
        {
            return SetThreadExecutionState(esFlags);
        }
        catch
        {
            return 0;
        }
    }

    private static void DispatchToUiThread(Action work)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            work();
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        _ = dispatcher.BeginInvoke(work);
    }
}
