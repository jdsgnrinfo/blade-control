using System.Runtime.InteropServices;
using BladeControl.Core.Diagnostics;
using BladeControl.Core.Hardware;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.Core.FnKeys;

/// <summary>
/// EXPERIMENTAL (Fn keys; remove the FnKeys folders to take it out). Watches
/// whether the Fn key is held. Windows never sees Fn itself, but in normal
/// device mode the keyboard also sends input report 0x04 on two
/// vendor collections of its keyboard interface: a list of the special keys
/// held, where 0x0A is Fn. Measured on a Blade 16 (2024), RZ09-0510, PID
/// 0x02B7; OpenRazer documents 0x01 for Fn on other Razer keyboards, so other
/// models may need another code. Only reads.
/// </summary>
internal sealed class RazerFnKeyReader : IDisposable
{
    private const byte ReportId = 0x04;
    private const byte FnCode = 0x0A;
    private const int ReportLength = 16;
    private const ushort GenericDesktopPage = 0x0001;
    private const ushort UndefinedUsage = 0x0000;
    private const uint GenericRead = 0x80000000;
    private const uint ShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private const uint FlagOverlapped = 0x40000000;
    private const int HidpStatusSuccess = 0x00110000;

    private readonly int _productId;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _run;

    // Fn as each open collection last reported it; Fn is held when any says so.
    private volatile bool[] _fnByCollection = [];

    public RazerFnKeyReader(int productId)
    {
        _productId = productId;
        _run = Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>Whether Fn is held now. False while the keyboard cannot be read.</summary>
    public bool IsFnDown => Array.IndexOf(_fnByCollection, true) >= 0;

    public void Dispose()
    {
        _stop.Cancel();

        try
        {
            _run.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Already logged by the loop.
        }

        _stop.Dispose();
    }

    // Opens the collections, reads until one fails (after sleep, or the device
    // goes away), then opens them again.
    private async Task RunAsync(CancellationToken stop)
    {
        var warned = false;

        while (!stop.IsCancellationRequested)
        {
            var handles = Open();

            if (handles.Count == 0)
            {
                if (!warned)
                    AppLog.Error("Fn keys: no readable Fn collection found; trying again every 5 s.");

                warned = true;
                await Pause(TimeSpan.FromSeconds(5), stop);
                continue;
            }

            AppLog.Info($"Fn keys: reading {handles.Count} collection(s).");
            warned = false;

            var fn = new bool[handles.Count];
            _fnByCollection = fn;

            using (var round = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                var reads = handles.Select((handle, index) => ReadAsync(handle, fn, index, round.Token)).ToList();
                await Task.WhenAny(reads);
                round.Cancel();

                try
                {
                    await Task.WhenAll(reads);
                }
                catch (Exception exception)
                {
                    // Each read logs its own end; the cancel above ends the rest.
                    if (exception is not OperationCanceledException)
                        AppLog.Error("Fn keys: a read ended with an error.", exception);
                }
            }

            _fnByCollection = [];

            foreach (var handle in handles)
                handle.Dispose();

            await Pause(TimeSpan.FromSeconds(2), stop);
        }
    }

    private static async Task ReadAsync(SafeFileHandle handle, bool[] fn, int index, CancellationToken cancel)
    {
        var report = new byte[ReportLength];

        try
        {
            // A HID handle cannot seek, which RandomAccess refuses; a FileStream
            // without a buffer reads one whole report per call. The stream does
            // closes the handle when the read ends; the loop's second close is harmless.
            await using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 0, isAsync: true);

            while (true)
            {
                var read = await stream.ReadAsync(report, cancel);

                if (read <= 0)
                    return;

                if (report[0] == ReportId)
                    fn[index] = Array.IndexOf(report, FnCode, 1, read - 1) >= 0;
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping, or another collection ended the round.
        }
        catch (Exception exception)
        {
            AppLog.Info($"Fn keys: a collection stopped answering ({exception.GetType().Name}: {exception.Message}).");
        }
        finally
        {
            fn[index] = false;
        }
    }

    private List<SafeFileHandle> Open()
    {
        try
        {
            return OpenCollections();
        }
        catch (Exception exception)
        {
            AppLog.Error("Fn keys: could not open the keyboard's collections.", exception);
            return [];
        }
    }

    private List<SafeFileHandle> OpenCollections()
    {
        var handles = new List<SafeFileHandle>();

        foreach (var path in HidDeviceLocator.FindPaths(RazerHidTransport.RazerVendorId, _productId))
        {
            var handle = CreateFile(path, GenericRead, ShareReadWrite, IntPtr.Zero, OpenExisting, FlagOverlapped, IntPtr.Zero);

            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }

            if (IsFnCollection(handle))
                handles.Add(handle);
            else
                handle.Dispose();
        }

        return handles;
    }

    // The two collections that carry report 0x04: generic desktop page, no usage, 16-byte input reports.
    private static bool IsFnCollection(SafeFileHandle handle)
    {
        if (!HidD_GetPreparsedData(handle, out var preparsed))
            return false;

        try
        {
            // HIDP_CAPS starts with Usage, UsagePage and InputReportByteLength (USHORTs); 64 bytes in all.
            var caps = new ushort[32];
            return HidP_GetCaps(preparsed, caps) == HidpStatusSuccess &&
                   caps[0] == UndefinedUsage && caps[1] == GenericDesktopPage && caps[2] == ReportLength;
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }

    private static async Task Pause(TimeSpan time, CancellationToken stop)
    {
        try
        {
            await Task.Delay(time, stop);
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsed);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsed);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsed, [Out] ushort[] caps);
}
