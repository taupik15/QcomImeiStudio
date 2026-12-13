using System.IO.Ports;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using QcomImeiStudio.Core;

namespace QcomImeiStudio.Drivers.Qualcomm;

public record PortCandidate(
    string PortName,
    string Description,
    string PnpDeviceId,
    bool IsQualcommVid,
    bool IsDiagVerified,
    string ProbeInfo)
{
    public override string ToString()
    {
        string tag = IsDiagVerified ? "[DIAG OK]" : (IsQualcommVid ? "[QCOM]" : "[COM]");
        return $"{tag} {PortName} - {Description}";
    }
}

public record NvResult(bool TransportOk, ushort NvStatus, byte[] Data, string StatusName);

public sealed class QcdmClient : IDisposable
{
    private SerialPort? _port;
    private readonly object _ioLock = new();

    public bool IsConnected => _port is { IsOpen: true };
    public string? ConnectedPortName => _port?.PortName;
    public bool VerboseHexLogging { get; set; } = true;
    public Action<string>? OnLog { get; set; }

    public static List<PortCandidate> ScanAndProbePorts(Action<string>? log = null)
    {
        var candidates = new List<PortCandidate>();
        var discovered = new Dictionary<string, (string Desc, string Pnp)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
            foreach (ManagementBaseObject obj in searcher.Get())
            {
                string name = obj["Name"]?.ToString() ?? "";
                string pnp = obj["PNPDeviceID"]?.ToString() ?? "";
                var match = Regex.Match(name, @"\((COM\d+)\)", RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    discovered[match.Groups[1].Value.ToUpperInvariant()] = (name, pnp);
                }
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[WARN] WMI port scan fallback: {ex.Message}");
        }

        foreach (string p in SerialPort.GetPortNames())
        {
            if (!discovered.ContainsKey(p))
                discovered[p] = (p, "");
        }

        foreach (var kv in discovered.OrderBy(k => k.Key))
        {
            string portName = kv.Key;
            string desc = kv.Value.Desc;
            string pnp = kv.Value.Pnp;
            bool isQcom = pnp.Contains("VID_05C6", StringComparison.OrdinalIgnoreCase)
                       || desc.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase)
                       || desc.Contains("DIAG", StringComparison.OrdinalIgnoreCase);

            bool diagOk = false;
            string probeInfo = "";

            if (isQcom)
            {
                log?.Invoke($"[PROBE] Menguji DIAG handshake pada {portName} ({desc})...");
                if (TryProbeDiag(portName, out string ver))
                {
                    diagOk = true;
                    probeInfo = ver;
                    log?.Invoke($"[PROBE OK] {portName} merespons DIAG! ({ver})");
                }
                else
                {
                    log?.Invoke($"[PROBE SKIP] {portName} bukan port DIAG atau tidak merespons.");
                }
            }

            candidates.Add(new PortCandidate(portName, desc, pnp, isQcom, diagOk, probeInfo));
        }

        return candidates
            .OrderByDescending(c => c.IsDiagVerified)
            .ThenByDescending(c => c.IsQualcommVid)
            .ThenBy(c => c.PortName)
            .ToList();
    }

    private static bool TryProbeDiag(string portName, out string versionSummary)
    {
        versionSummary = "";
        try
        {
            using var sp = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 500,
                WriteTimeout = 500,
                DtrEnable = true,
                RtsEnable = true
            };
            sp.Open();
            sp.DiscardInBuffer();
            sp.DiscardOutBuffer();

            byte[] req = HdlcCodec.Wrap(new byte[] { 0x00 }); // DIAG_VERNO_F
            sp.Write(req, 0, req.Length);

            var frame = ReadHdlcFrame(sp, 600);
            if (frame != null && HdlcCodec.TryUnwrap(frame, out byte[] payload) && payload.Length > 10 && payload[0] == 0x00)
            {
                versionSummary = ParseVersionResponse(payload);
                return true;
            }
        }
        catch
        {
            // Port sibuk / bukan DIAG
        }
        return false;
    }

    public void Connect(string portName)
    {
        Disconnect();
        _port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 1500,
            WriteTimeout = 1500,
            DtrEnable = true,
            RtsEnable = true
        };
        _port.Open();
        _port.DiscardInBuffer();
        _port.DiscardOutBuffer();
        Log($"[CONN] Terhubung ke {portName} @ 115200 bps.");
    }

    public void Disconnect()
    {
        if (_port != null)
        {
            try
            {
                if (_port.IsOpen) _port.Close();
                _port.Dispose();
            }
            catch { }
            _port = null;
            Log("[CONN] Koneksi port ditutup.");
        }
    }

    public byte[]? SendDiagCommand(byte[] payload, int timeoutMs = 1500, bool suppressHexLog = false)
    {
        lock (_ioLock)
        {
            if (_port == null || !_port.IsOpen)
                throw new InvalidOperationException("Port belum terhubung.");

            _port.DiscardInBuffer();
            byte[] packet = HdlcCodec.Wrap(payload);

            if (VerboseHexLogging && !suppressHexLog)
                Log($"  TX >> {ImeiHelper.ToHex(payload)}");

            _port.Write(packet, 0, packet.Length);

            byte[]? rawFrame = ReadHdlcFrame(_port, timeoutMs);
            if (rawFrame == null)
            {
                if (!suppressHexLog) Log("  RX << [TIMEOUT]");
                return null;
            }

            if (!HdlcCodec.TryUnwrap(rawFrame, out byte[] resp))
            {
                if (!suppressHexLog) Log($"  RX << [CRC/FRAME ERROR] {ImeiHelper.ToHex(rawFrame)}");
                return null;
            }

            if (VerboseHexLogging && !suppressHexLog)
                Log($"  RX << {ImeiHelper.ToHex(resp)}");

            return resp;
        }
    }

    private static byte[]? ReadHdlcFrame(SerialPort port, int timeoutMs)
    {
        var buffer = new List<byte>(256);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        port.ReadTimeout = 100;

        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                int b = port.ReadByte();
                if (b < 0) continue;

                if (b == HdlcCodec.Flag)
                {
                    if (buffer.Count > 0)
                    {
                        buffer.Add(HdlcCodec.Flag);
                        return buffer.ToArray();
                    }
                    continue;
                }
                buffer.Add((byte)b);
            }
            catch (TimeoutException)
            {
                // Lanjutkan polling sampai batas timeoutMs
            }
        }
        return null;
    }

    public string ReadModemVersion()
    {
        var resp = SendDiagCommand(new byte[] { 0x00 });
        if (resp == null || resp.Length < 12 || resp[0] != 0x00)
            return "Gagal membaca versi modem (DIAG_VERNO_F).";

        return ParseVersionResponse(resp);
    }

    private static string ParseVersionResponse(byte[] resp)
    {
        string ExtractAscii(int offset, int len)
        {
            if (resp.Length < offset + len) return "";
            var sb = new StringBuilder();
            for (int i = offset; i < offset + len; i++)
            {
                if (resp[i] >= 32 && resp[i] <= 126) sb.Append((char)resp[i]);
            }
            return sb.ToString().Trim();
        }

        string compDate = ExtractAscii(1, 11);
        string compTime = ExtractAscii(12, 8);
        string relDate = ExtractAscii(20, 11);
        string verDir = ExtractAscii(39, 8);
        return $"Build: {verDir} | Comp: {compDate} {compTime} | Rel: {relDate}";
    }

    public bool UnlockSpc(string spc = "000000")
    {
        if (spc.Length != 6) throw new ArgumentException("SPC harus 6 digit.");
        var req = new byte[7];
        req[0] = 0x41; // DIAG_SPC_F
        Encoding.ASCII.GetBytes(spc, 0, 6, req, 1);

        var resp = SendDiagCommand(req);
        bool ok = resp is { Length: >= 2 } && resp[0] == 0x41 && resp[1] == 0x01;
        Log(ok ? $"[SPC] Unlock SPC '{spc}' BERHASIL." : $"[SPC] Unlock SPC '{spc}' DITOLAK/GAGAL.");
        return ok;
    }

    public NvResult ReadNvItem(ushort nvId, bool suppressHexLog = false)
    {
        var req = new byte[133];
        req[0] = 0x26; // DIAG_NV_READ_F
        req[1] = (byte)(nvId & 0xFF);
        req[2] = (byte)((nvId >> 8) & 0xFF);

        var resp = SendDiagCommand(req, 1200, suppressHexLog);
        if (resp == null || resp.Length < 133 || resp[0] != 0x26)
            return new NvResult(false, 0xFFFF, Array.Empty<byte>(), "NO_RESPONSE_OR_REJECTED");

        var data = new byte[128];
        Buffer.BlockCopy(resp, 3, data, 0, 128);
        ushort status = (ushort)(resp[131] | (resp[132] << 8));
        return new NvResult(true, status, data, DescribeNvStatus(status));
    }

    public NvResult WriteNvItem(ushort nvId, byte[] data, bool suppressHexLog = false)
    {
        var req = new byte[133];
        req[0] = 0x27; // DIAG_NV_WRITE_F
        req[1] = (byte)(nvId & 0xFF);
        req[2] = (byte)((nvId >> 8) & 0xFF);
        Buffer.BlockCopy(data, 0, req, 3, Math.Min(data.Length, 128));

        var resp = SendDiagCommand(req, 1500, suppressHexLog);
        if (resp == null || resp.Length < 133 || resp[0] != 0x27)
            return new NvResult(false, 0xFFFF, Array.Empty<byte>(), "NO_RESPONSE_OR_REJECTED");

        var echo = new byte[128];
        Buffer.BlockCopy(resp, 3, echo, 0, 128);
        ushort status = (ushort)(resp[131] | (resp[132] << 8));
        return new NvResult(true, status, echo, DescribeNvStatus(status));
    }

    /// <summary>
    /// Baca NV terindeks Dual-SIM via DIAG_SUBSYS_CNV (0x4B 0x30 0x01 0x00). Context 0 = SIM1, 1 = SIM2.
    /// </summary>
    public NvResult ReadNvItemIndexed(ushort nvId, ushort context)
    {
        var req = new byte[138];
        req[0] = 0x4B; // DIAG_SUBSYS_CMD_F
        req[1] = 0x30; // DIAG_SUBSYS_CNV
        req[2] = 0x01; // NV_READ_EXT
        req[3] = 0x00;
        req[4] = (byte)(nvId & 0xFF);
        req[5] = (byte)((nvId >> 8) & 0xFF);
        req[6] = (byte)(context & 0xFF);
        req[7] = (byte)((context >> 8) & 0xFF);

        var resp = SendDiagCommand(req, 1500);
        if (resp == null || resp.Length < 138 || resp[0] != 0x4B || resp[1] != 0x30)
            return new NvResult(false, 0xFFFF, Array.Empty<byte>(), "SUBSYS_NOT_SUPPORTED");

        var data = new byte[128];
        Buffer.BlockCopy(resp, 8, data, 0, 128);
        ushort status = (ushort)(resp[136] | (resp[137] << 8));
        return new NvResult(true, status, data, DescribeNvStatus(status));
    }

    /// <summary>
    /// Tulis NV terindeks Dual-SIM via DIAG_SUBSYS_CNV (0x4B 0x30 0x02 0x00). Context 1 = SIM2.
    /// </summary>
    public NvResult WriteNvItemIndexed(ushort nvId, ushort context, byte[] data)
    {
        var req = new byte[138];
        req[0] = 0x4B;
        req[1] = 0x30;
        req[2] = 0x02; // NV_WRITE_EXT
        req[3] = 0x00;
        req[4] = (byte)(nvId & 0xFF);
        req[5] = (byte)((nvId >> 8) & 0xFF);
        req[6] = (byte)(context & 0xFF);
        req[7] = (byte)((context >> 8) & 0xFF);
        Buffer.BlockCopy(data, 0, req, 8, Math.Min(data.Length, 128));

        var resp = SendDiagCommand(req, 1500);
        if (resp == null || resp.Length < 138 || resp[0] != 0x4B || resp[1] != 0x30)
            return new NvResult(false, 0xFFFF, Array.Empty<byte>(), "SUBSYS_NOT_SUPPORTED");

        var echo = new byte[128];
        Buffer.BlockCopy(resp, 8, echo, 0, 128);
        ushort status = (ushort)(resp[136] | (resp[137] << 8));
        return new NvResult(true, status, echo, DescribeNvStatus(status));
    }

    /// <summary>
    /// Flush jurnal EFS2 agar perubahan NV tersimpan permanen ke flash sebelum reboot.
    /// </summary>
    public async Task<bool> Efs2SyncAsync()
    {
        Log("[EFS2] Mengirim perintah EFS2_DIAG_SYNC_NO_WAIT (4B 13 30 00)...");
        byte[] req = { 0x4B, 0x13, 0x30, 0x00, 0x01, 0x00, 0x2F, 0x00 };
        var resp = SendDiagCommand(req, 2000);

        if (resp == null || resp.Length < 14 || resp[0] != 0x4B || resp[1] != 0x13)
        {
            Log("[EFS2] Peringatan: Modem tidak membalas EFS2 Sync standar.");
            return false;
        }

        uint syncToken = BitConverter.ToUInt32(resp, 6);
        uint errno = BitConverter.ToUInt32(resp, 10);
        if (errno != 0)
        {
            Log($"[EFS2] Sync mengembalikan errno={errno}.");
            return false;
        }

        Log($"[EFS2] Sync diterima (token={syncToken}). Menunggu konfirmasi selesai...");

        for (int attempt = 1; attempt <= 10; attempt++)
        {
            await Task.Delay(350);
            var poll = new byte[12];
            poll[0] = 0x4B;
            poll[1] = 0x13;
            poll[2] = 0x31; // EFS2_DIAG_SYNC_GET_STATUS
            poll[3] = 0x00;
            poll[4] = (byte)(attempt & 0xFF);
            poll[5] = 0x00;
            Buffer.BlockCopy(BitConverter.GetBytes(syncToken), 0, poll, 6, 4);
            poll[10] = 0x2F;
            poll[11] = 0x00;

            var statusResp = SendDiagCommand(poll, 1500);
            if (statusResp is { Length: >= 14 } && statusResp[0] == 0x4B && statusResp[1] == 0x13)
            {
                uint syncState = BitConverter.ToUInt32(statusResp, 6);
                uint stErr = BitConverter.ToUInt32(statusResp, 10);
                if (stErr == 0 && syncState == 1)
                {
                    Log("[EFS2] Sinkronisasi EFS2 SELESAI (aman untuk reboot).");
                    return true;
                }
            }
        }

        Log("[EFS2] Sync terkirim, status polling belum selesai dalam 3.5 detik (tunggu 3 detik sebelum reboot).");
        return true;
    }

    public async Task SafeRebootAsync()
    {
        Log("[REBOOT] Mengirim mode Offline (0x29 0x01 0x00)...");
        SendDiagCommand(new byte[] { 0x29, 0x01, 0x00 }, 1000);
        await Task.Delay(600);
        Log("[REBOOT] Mengirim perintah Reset (0x29 0x02 0x00)...");
        SendDiagCommand(new byte[] { 0x29, 0x02, 0x00 }, 1000);
        Disconnect();
    }

    public static string DescribeNvStatus(ushort status) => status switch
    {
        0 => "NV_DONE_S (OK)",
        1 => "NV_BUSY_S",
        2 => "NV_BADCMD_S",
        3 => "NV_FULL_S",
        4 => "NV_FAIL_S",
        5 => "NV_NOTACTIVE_S",
        6 => "NV_BADPARM_S",
        7 => "NV_READONLY_S (Terkunci/Write-Protected)",
        8 => "NV_BADTG_S",
        9 => "NV_NOMEM_S",
        10 => "NV_NOTALLOC_S",
        _ => $"NV_UNKNOWN ({status})"
    };

    private void Log(string msg) => OnLog?.Invoke(msg);

    public void Dispose() => Disconnect();
}
