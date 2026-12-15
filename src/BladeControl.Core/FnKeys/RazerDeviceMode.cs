using BladeControl.Core.Hardware;

namespace BladeControl.Core.FnKeys;

/// <summary>
/// EXPERIMENTAL (Fn keys). The keyboard's device mode. In normal mode (0x00)
/// the firmware handles the Fn row itself (volume, brightness, media) and
/// reports Fn for <see cref="RazerFnKeyReader"/>. In driver mode (0x03),
/// which Razer's software sets, the Fn row does nothing without that software:
/// a killed Synapse leaves the keyboard there. Commands from OpenRazer.
/// </summary>
internal static class RazerDeviceMode
{
    private const ushort GetDeviceMode = 0x0084;
    private const ushort SetDeviceMode = 0x0004;
    public const byte Normal = 0x00;

    public static byte Read(IRazerTransport transport) =>
        RazerHidPacket.GetArgument(transport.Send(GetDeviceMode, [0x00, 0x00]), 0);

    public static void SetNormal(IRazerTransport transport) =>
        transport.Send(SetDeviceMode, [Normal, 0x00]);
}
