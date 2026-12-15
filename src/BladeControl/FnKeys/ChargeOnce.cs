using System.Windows.Threading;
using BladeControl.Core.Diagnostics;
using BladeControl.Core.Hardware;
using BladeControl.Core.Models;
using BladeControl.Services;

namespace BladeControl.FnKeys;

/// <summary>
/// EXPERIMENTAL (Fn keys). Fn+B, as on Razer's software: charge to 100% once,
/// then the charge limit again. The limit is only lifted in the controller;
/// the saved setting is not touched, so the app puts the limit back at its
/// next start even if it closes before the battery is full.
/// </summary>
internal sealed class ChargeOnce : IDisposable
{
    // The battery counts as full at 100%, or when it stops charging above 95%
    // with the charger in (firmware often stops a little short of 100%), once
    // it has been seen charging: right after the limit is lifted the
    // controller may not have started yet.
    private const double FullPercent = 99.5;
    private const double StoppedNearFullPercent = 95;

    private readonly AppServices _services;
    private readonly Action<string, string, bool> _notify;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private bool _sawCharging;
    private bool _restoreFailed;

    /// <param name="notify">Shows a notice: name, status, and whether it went well.</param>
    public ChargeOnce(AppServices services, Action<string, string, bool> notify)
    {
        _services = services;
        _notify = notify;
        _timer.Tick += async (_, _) => await CheckAsync();
    }

    public bool IsActive => _timer.IsEnabled;

    /// <summary>Starts a full charge, or, when one is running, stops it and puts the limit back.</summary>
    public async Task ToggleAsync()
    {
        if (_services.Model?.HasChargeLimit != true)
        {
            _notify("Full charge", "This laptop has no charge limit", false);
            return;
        }

        if (IsActive)
        {
            await RestoreAsync();
            _notify("Full charge", "Stopped: the limit is back on", true);
            return;
        }

        if (SavedLimit() is not int limit)
        {
            _notify("Full charge", "No charge limit is set", false);
            return;
        }

        try
        {
            await _services.ChargeLimit.SetChargeLimitAsync(BatteryLimitRange.NoLimit);
            _sawCharging = false;
            _restoreFailed = false;
            _timer.Start();
            AppLog.Info($"Fn keys: charging to 100% once, then {limit}% again.");
            _notify("Full charge", $"To 100% once, then {limit}%", true);
        }
        catch (Exception exception)
        {
            AppLog.Error("Fn keys: could not lift the charge limit.", exception);
            _notify("Full charge", "Could not lift the limit", false);
        }
    }

    /// <summary>At exit: the limit back now rather than at the next start.</summary>
    public void Dispose()
    {
        if (IsActive && SavedLimit() is int limit)
        {
            _timer.Stop();

            try
            {
                _services.ChargeLimit.SetChargeLimitAsync(limit).Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception exception)
            {
                AppLog.Error("Fn keys: could not put the charge limit back at exit.", exception);
            }
        }
    }

    private async Task CheckAsync()
    {
        // A restore that failed is tried again each minute.
        if (_restoreFailed)
        {
            if (await RestoreAsync())
                _notify("Full charge", "Done: the limit is back on", true);

            return;
        }

        if (BatteryReader.Read() is not { RemainingMilliwattHours: int remaining, FullChargeMilliwattHours: int full } battery || full <= 0)
            return;

        var percent = 100.0 * remaining / full;
        _sawCharging |= battery.Charging;

        if (percent >= FullPercent || (_sawCharging && battery.PluggedIn && !battery.Charging && percent >= StoppedNearFullPercent))
        {
            AppLog.Info($"Fn keys: full charge reached ({percent:0}%).");

            if (await RestoreAsync())
                _notify("Full charge", "Done: the limit is back on", true);
        }
    }

    /// <summary>Puts the saved limit back. False when the controller did not take it: the timer keeps going and tries again.</summary>
    private async Task<bool> RestoreAsync()
    {
        if (SavedLimit() is not int limit)
        {
            _timer.Stop();
            return true;
        }

        try
        {
            await _services.ChargeLimit.SetChargeLimitAsync(limit);
            _timer.Stop();
            _restoreFailed = false;
            return true;
        }
        catch (Exception exception)
        {
            AppLog.Error("Fn keys: could not put the charge limit back; trying again in a minute.", exception);

            if (!_restoreFailed)
                _notify("Full charge", "Could not put the limit back", false);

            _restoreFailed = true;
            return false;
        }
    }

    // The limit chosen on the Battery page; null when charging is not limited.
    private int? SavedLimit() =>
        _services.Settings.BatteryChargeLimit is int limit && limit < BatteryLimitRange.NoLimit ? limit : null;
}
