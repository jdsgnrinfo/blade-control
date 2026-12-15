using System.Windows.Threading;
using BladeControl.Core.Diagnostics;
using BladeControl.Core.FnKeys;
using BladeControl.Core.Hardware;
using BladeControl.Core.Models;
using BladeControl.Core.Platform;
using BladeControl.Core.Services;
using BladeControl.Services;
using BladeControl.ViewModels;
using BladeControl.Views;
using Microsoft.Win32;

namespace BladeControl.FnKeys;

/// <summary>
/// EXPERIMENTAL: the Fn shortcuts Razer's software handles, without it.
/// Fn+T touchpad on/off, Fn+P next performance mode, Fn+R 60 Hz / fastest
/// refresh rate, Fn+B charge to 100% once. Measured on a Blade 16 (2024).
/// To take it out: delete the two FnKeys folders, the FnKeys lines in
/// App.xaml.cs, and ShowFnNotice in ModeToastWindow.
/// </summary>
internal sealed class FnShortcuts : IDisposable
{
    private const int KeyB = 0x42;
    private const int KeyP = 0x50;
    private const int KeyR = 0x52;
    private const int KeyT = 0x54;
    private const string TouchpadKey = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status";

    // The order of the mode buttons; Fn+P steps through the ones that can be picked now.
    private static readonly PerformanceMode[] ModeOrder =
        [PerformanceMode.Silent, PerformanceMode.Balanced, PerformanceMode.Custom, PerformanceMode.Performance];

    private readonly MainViewModel _viewModel;
    private readonly Func<PerformanceMode, Task> _switchMode;
    private readonly Dispatcher _dispatcher;
    private readonly ChargeOnce _chargeOnce;
    private readonly RazerFnKeyReader? _reader;
    private readonly FnKeyHook? _hook;

    /// <param name="switchMode">Switches mode the way the mode shortcuts do, with their notice.</param>
    public FnShortcuts(MainViewModel viewModel, Func<PerformanceMode, Task> switchMode)
    {
        _viewModel = viewModel;
        _switchMode = switchMode;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _chargeOnce = new ChargeOnce(viewModel.Services, Notify);

        if (viewModel.Services.Model is not { } model)
        {
            AppLog.Info("Fn keys: no supported laptop found; off.");
            return;
        }

        _ = Task.Run(() => MakeSureOfNormalMode(viewModel.Services));
        _reader = new RazerFnKeyReader(model.ProductId);
        _hook = new FnKeyHook([KeyT, KeyP, KeyR, KeyB], () => _reader.IsFnDown, key => _dispatcher.BeginInvoke(() => _ = OnPressedAsync(key)));
        AppLog.Info("Fn keys: on (Fn+T, Fn+P, Fn+R, Fn+B).");
    }

    public void Dispose()
    {
        _hook?.Dispose();
        _reader?.Dispose();
        _chargeOnce.Dispose();
    }

    // Driver mode, which a killed Razer app leaves behind, turns the whole Fn
    // row off. Left alone while Razer's software runs: it wants driver mode.
    private static void MakeSureOfNormalMode(AppServices services)
    {
        try
        {
            if (services.RazerSoftware.GetStatus().Running > 0)
            {
                AppLog.Info("Fn keys: Razer software is running; the device mode is left to it.");
                return;
            }

            using var transport = new RazerHidTransport();
            var mode = RazerDeviceMode.Read(transport);

            if (mode == RazerDeviceMode.Normal)
                return;

            RazerDeviceMode.SetNormal(transport);
            AppLog.Info($"Fn keys: the keyboard was in device mode 0x{mode:X2}; set to normal (0x00).");
        }
        catch (Exception exception)
        {
            AppLog.Error("Fn keys: could not check the keyboard's device mode.", exception);
        }
    }

    private async Task OnPressedAsync(int key)
    {
        try
        {
            switch (key)
            {
                case KeyT:
                    await ToggleTouchpadAsync();
                    break;
                case KeyP:
                    await NextModeAsync();
                    break;
                case KeyR:
                    await SwitchRefreshRateAsync();
                    break;
                case KeyB:
                    await _chargeOnce.ToggleAsync();
                    break;
            }
        }
        catch (Exception exception)
        {
            AppLog.Error($"Fn keys: the action for key 0x{key:X2} failed.", exception);
        }
    }

    private async Task ToggleTouchpadAsync()
    {
        if (!WindowsTouchpad.Toggle())
        {
            AppLog.Error("Fn keys: Windows did not take the touchpad key.");
            Notify("Touchpad", "Windows did not take the key", false);
            return;
        }

        // Windows updates its setting a moment after the key.
        await Task.Delay(300);
        using var status = Registry.CurrentUser.OpenSubKey(TouchpadKey);
        var state = status?.GetValue("Enabled") switch
        {
            1 => "On",
            0 => "Off",
            _ => "Switched"
        };

        AppLog.Info($"Fn+T: touchpad {state}.");
        Notify("Touchpad", state, true);
    }

    private async Task NextModeAsync()
    {
        var performance = _viewModel.Performance;
        var modes = ModeOrder.Where(performance.CanPick).ToList();

        if (modes.Count == 0)
        {
            Notify("Performance mode", "No mode can be picked now", false);
            return;
        }

        var current = performance.CurrentMode is { } mode ? modes.IndexOf(mode) : -1;
        await _switchMode(modes[(current + 1) % modes.Count]);
    }

    // Between 60 Hz and the screen's fastest rate, as the Display page would pick them.
    private async Task SwitchRefreshRateAsync()
    {
        var choices = _viewModel.Display.RefreshChoices.Where(choice => choice.Mode.FixedHz is not null).ToList();
        var slow = choices.FirstOrDefault(choice => choice.Mode.FixedHz == DisplayRefreshMode.OnBatteryHz);
        var fast = choices.MaxBy(choice => choice.Mode.FixedHz);

        if (slow is null || fast is null || slow == fast)
        {
            Notify("Refresh rate", "Only one rate is offered", false);
            return;
        }

        var display = new DisplayService();
        var now = display.GetInternalDisplayInfo()?.RefreshRateHz ?? 0;
        var target = now >= fast.Mode.FixedHz ? slow : fast;
        target.IsSelected = true;

        // The page applies it on its own; say what the screen runs at a moment later.
        await Task.Delay(1000);
        var after = display.GetInternalDisplayInfo()?.RefreshRateHz;
        var applied = after == target.Mode.FixedHz;
        AppLog.Info($"Fn+R: {now} Hz -> {after} Hz (wanted {target.Mode.FixedHz} Hz).");
        Notify("Refresh rate", $"{after} Hz", applied);
    }

    private static void Notify(string name, string status, bool applied) =>
        ModeToastWindow.ShowFnNotice(name, status, applied);
}
