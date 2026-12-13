namespace QcomImeiStudio.Drivers.MediaTek;

/// <summary>
/// Slot ekspansi v2 untuk chipset MediaTek (VID_0E8D):
/// 1. AT Command VCOM (AT+EGMR)
/// 2. META Mode via P/Invoke META_DLL.dll
/// 3. BROM/NVRAM via Process Bridge ke mtkclient
/// </summary>
public interface IMtkDriver
{
    string ModeName { get; }
    Task<bool> ConnectAsync(CancellationToken ct);
}

public sealed class MtkDriverPlaceholder : IMtkDriver
{
    public string ModeName => "MediaTek Module (Planned v2)";
    public Task<bool> ConnectAsync(CancellationToken ct) =>
        throw new NotImplementedException("Modul MediaTek akan diaktifkan pada v2.");
}
