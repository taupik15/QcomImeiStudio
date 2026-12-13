using System.Diagnostics;
using System.IO.Ports;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace QcomImeiStudio.Drivers.Qualcomm;

public record EdlPortCandidate(string PortName, string Description, string PnpDeviceId, bool Is9008)
{
    public override string ToString() => Is9008 ? $"[EDL 9008] {PortName} - {Description}" : $"[COM] {PortName} - {Description}";
}

public record GptPartition(
    string Name,
    ulong FirstLba,
    ulong LastLba,
    int SectorSize,
    bool IsEfsCritical)
{
    public ulong SectorCount => LastLba >= FirstLba ? (LastLba - FirstLba + 1) : 0;
    public ulong SizeBytes => SectorCount * (ulong)SectorSize;
    public double SizeKb => SizeBytes / 1024.0;
}

public sealed class EdlSaharaFirehoseClient : IDisposable
{
    private SerialPort? _port;
    private readonly List<byte> _rxBuf = new(65536);

    public bool IsFirehoseReady { get; private set; }
    public int SectorSize { get; private set; } = 512;
    public int MaxPayloadBytes { get; private set; } = 16384;
    public Action<string>? OnLog { get; set; }

    private static readonly HashSet<string> EfsPartitionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "modemst1", "modemst2", "fsg", "fsc"
    };

    public static List<EdlPortCandidate> ScanEdlPorts(Action<string>? log = null)
    {
        var results = new List<EdlPortCandidate>();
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
                    discovered[match.Groups[1].Value.ToUpperInvariant()] = (name, pnp);
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[EDL WARN] WMI fallback: {ex.Message}");
        }

        foreach (string p in SerialPort.GetPortNames())
            if (!discovered.ContainsKey(p)) discovered[p] = (p, "");

        foreach (var kv in discovered.OrderBy(k => k.Key))
        {
            bool is9008 = kv.Value.Pnp.Contains("PID_9008", StringComparison.OrdinalIgnoreCase)
                       || kv.Value.Desc.Contains("9008", StringComparison.OrdinalIgnoreCase)
                       || kv.Value.Desc.Contains("QDLoader", StringComparison.OrdinalIgnoreCase);

            results.Add(new EdlPortCandidate(kv.Key, kv.Value.Desc, kv.Value.Pnp, is9008));
        }

        return results.OrderByDescending(r => r.Is9008).ThenBy(r => r.PortName).ToList();
    }

    public async Task ConnectAndInitFirehoseAsync(
        string comPort,
        string programmerPath,
        Action<int, int>? onUploadProgress,
        CancellationToken ct)
    {
        if (!File.Exists(programmerPath))
            throw new FileNotFoundException("File Firehose programmer (.mbn/.elf) tidak ditemukan.", programmerPath);

        byte[] progBytes = await File.ReadAllBytesAsync(programmerPath, ct);
        if (progBytes.Length < 4096)
            throw new InvalidOperationException("File programmer terlalu kecil atau korup.");

        Disconnect();
        IsFirehoseReady = false;
        _rxBuf.Clear();

        await Task.Run(() =>
        {
            _port = new SerialPort(comPort, 115200, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 1000,
                WriteTimeout = 3000,
                ReadBufferSize = 131072,
                WriteBufferSize = 131072,
                DtrEnable = true,
                RtsEnable = true
            };
            _port.Open();
            Log($"[EDL] Port {comPort} terbuka. Menunggu paket Sahara HELLO...");

            // 1. Sahara Handshake & Upload Programmer
            bool saharaUploaded = RunSaharaHandshake(progBytes, onUploadProgress, ct);
            if (saharaUploaded)
            {
                Log("[EDL] Programmer Firehose berhasil diunggah. Menunggu inisialisasi Firehose...");
                Thread.Sleep(800);
            }

            // 2. Firehose Configure
            ConfigureFirehose(ct);
            IsFirehoseReady = true;
            Log($"[FIREHOSE] Siap! Storage=eMMC, SectorSize={SectorSize}, MaxPayload={MaxPayloadBytes} bytes.");
        }, ct);
    }

    private bool RunSaharaHandshake(byte[] progBytes, Action<int, int>? onProgress, CancellationToken ct)
    {
        byte[]? header;
        try
        {
            header = ReadExactBytes(8, 3000, ct);
        }
        catch (TimeoutException)
        {
            Log("[SAHARA] Tidak ada paket HELLO (HP mungkin sudah berada di mode Firehose). Mencoba langsung Configure...");
            return false;
        }

        uint cmd = BitConverter.ToUInt32(header, 0);
        uint len = BitConverter.ToUInt32(header, 4);

        if (cmd != 0x01 || len < 48 || len > 128)
        {
            // Cek apakah ini respon XML Firehose langsung
            string textProbe = Encoding.ASCII.GetString(header);
            if (textProbe.Contains("<?xml") || textProbe.Contains("<data"))
            {
                _rxBuf.InsertRange(0, header);
                Log("[SAHARA] Terdeteksi respon XML Firehose langsung. Lewati tahap upload Sahara.");
                return false;
            }
            throw new InvalidOperationException($"Paket awal Sahara tidak valid (cmd=0x{cmd:X}, len={len}). Cabut-colok HP ke EDL 9008 lalu ulangi.");
        }

        byte[] helloBody = ReadExactBytes((int)len - 8, 2000, ct);
        uint version = BitConverter.ToUInt32(helloBody, 0);
        uint verSupported = BitConverter.ToUInt32(helloBody, 4);
        uint mode = BitConverter.ToUInt32(helloBody, 16);
        Log($"[SAHARA] HELLO diterima: version={version}, supported={verSupported}, mode={mode}");

        // Kirim HELLO_RESP (cmd=0x02, len=48, mode=0 Image Transfer Pending)
        var resp = new byte[48];
        Buffer.BlockCopy(BitConverter.GetBytes(0x02u), 0, resp, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(48u), 0, resp, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(version), 0, resp, 8, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(verSupported), 0, resp, 12, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(0u), 0, resp, 16, 4); // status OK
        Buffer.BlockCopy(BitConverter.GetBytes(0u), 0, resp, 20, 4); // mode 0
        WriteBytes(resp);

        int totalSent = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            byte[] pktHdr = ReadExactBytes(8, 5000, ct);
            uint pCmd = BitConverter.ToUInt32(pktHdr, 0);
            uint pLen = BitConverter.ToUInt32(pktHdr, 4);
            byte[] pBody = pLen > 8 ? ReadExactBytes((int)pLen - 8, 5000, ct) : Array.Empty<byte>();

            if (pCmd == 0x03) // CMD_READ_DATA (32-bit)
            {
                uint offset = BitConverter.ToUInt32(pBody, 4);
                uint reqLen = BitConverter.ToUInt32(pBody, 8);
                SendProgrammerSlice(progBytes, offset, reqLen);
                totalSent += (int)reqLen;
                onProgress?.Invoke(Math.Min(totalSent, progBytes.Length), progBytes.Length);
            }
            else if (pCmd == 0x12) // CMD_READ_DATA_64 (64-bit)
            {
                ulong offset = BitConverter.ToUInt64(pBody, 8);
                ulong reqLen = BitConverter.ToUInt64(pBody, 16);
                SendProgrammerSlice(progBytes, offset, reqLen);
                totalSent += (int)reqLen;
                onProgress?.Invoke(Math.Min(totalSent, progBytes.Length), progBytes.Length);
            }
            else if (pCmd == 0x04) // CMD_END_IMAGE_TX
            {
                uint imgId = pBody.Length >= 4 ? BitConverter.ToUInt32(pBody, 0) : 0;
                uint status = pBody.Length >= 8 ? BitConverter.ToUInt32(pBody, 4) : 0xFF;
                if (status != 0)
                {
                    string hint = status is 0x0D or 0x0E or 0x14
                        ? " (Secure Boot / tanda tangan programmer tidak cocok dengan HP!)"
                        : "";
                    throw new InvalidOperationException($"Sahara END_IMAGE_TX gagal: imgId={imgId}, status=0x{status:X2}{hint}");
                }

                Log("[SAHARA] Transfer programmer selesai (status=0). Mengirim CMD_DONE...");
                var donePkt = new byte[8];
                Buffer.BlockCopy(BitConverter.GetBytes(0x05u), 0, donePkt, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(8u), 0, donePkt, 4, 4);
                WriteBytes(donePkt);

                byte[] doneRespHdr = ReadExactBytes(8, 3000, ct);
                uint dLen = BitConverter.ToUInt32(doneRespHdr, 4);
                if (dLen > 8) ReadExactBytes((int)dLen - 8, 3000, ct);
                Log("[SAHARA] CMD_DONE_RESP OK!");
                return true;
            }
            else
            {
                throw new InvalidOperationException($"Perintah Sahara tidak dikenali: 0x{pCmd:X2} (len={pLen}).");
            }
        }
    }

    private void SendProgrammerSlice(byte[] progBytes, ulong offset, ulong length)
    {
        if (offset > (ulong)progBytes.Length)
            throw new InvalidOperationException($"Sahara meminta offset {offset} di luar ukuran programmer ({progBytes.Length}).");

        int start = (int)offset;
        int len = (int)Math.Min(length, (ulong)(progBytes.Length - start));
        const int chunk = 4096;
        int pos = 0;
        while (pos < len)
        {
            int n = Math.Min(chunk, len - pos);
            _port!.Write(progBytes, start + pos, n);
            pos += n;
        }
    }

    private void ConfigureFirehose(CancellationToken ct)
    {
        SectorSize = 512;
        MaxPayloadBytes = 16384;

        string xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><data><configure MemoryName=\"eMMC\" Verbose=\"0\" AlwaysValidate=\"0\" MaxDigestTableSizeInBytes=\"8192\" MaxPayloadSizeToTargetInBytes=\"{MaxPayloadBytes}\" ZlpAwareHost=\"1\" SkipStorageInit=\"0\" /></data>";
        Log("[FIREHOSE] Mengirim <configure MemoryName=\"eMMC\" ... />");
        WriteXml(xml);

        var resp = WaitForFirehoseResponse(5000, ct);
        string val = resp.Attribute("value")?.Value ?? "";

        if (!val.Equals("ACK", StringComparison.OrdinalIgnoreCase))
        {
            // Negosiasi ulang jika target minta MaxPayloadSizeToTargetInBytes lebih kecil
            string? suggested = resp.Attribute("MaxPayloadSizeToTargetInBytes")?.Value;
            if (int.TryParse(suggested, out int newMax) && newMax >= 4096 && newMax < MaxPayloadBytes)
            {
                MaxPayloadBytes = newMax;
                Log($"[FIREHOSE] Target meminta MaxPayload={MaxPayloadBytes}. Mengirim ulang <configure>...");
                string retryXml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><data><configure MemoryName=\"eMMC\" Verbose=\"0\" AlwaysValidate=\"0\" MaxDigestTableSizeInBytes=\"8192\" MaxPayloadSizeToTargetInBytes=\"{MaxPayloadBytes}\" ZlpAwareHost=\"1\" SkipStorageInit=\"0\" /></data>";
                WriteXml(retryXml);
                resp = WaitForFirehoseResponse(5000, ct);
                val = resp.Attribute("value")?.Value ?? "";
            }
        }

        if (!val.Equals("ACK", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Firehose <configure> ditolak (value={val}).");
    }

    public async Task<List<GptPartition>> ReadGptPartitionsAsync(CancellationToken ct)
    {
        EnsureReady();
        return await Task.Run(() =>
        {
            Log("[FIREHOSE] Membaca Primary GPT (LBA 0..33)...");
            byte[] gptRaw = ReadSectors(0, 34, ct);

            if (gptRaw.Length < 1024 || Encoding.ASCII.GetString(gptRaw, 512, 8) != "EFI PART")
                throw new InvalidOperationException("Signature 'EFI PART' tidak ditemukan di LBA 1. Pastikan MemoryName=eMMC dan SectorSize=512.");

            ulong partEntryLba = BitConverter.ToUInt64(gptRaw, 512 + 72);
            uint numEntries = BitConverter.ToUInt32(gptRaw, 512 + 80);
            uint entrySize = BitConverter.ToUInt32(gptRaw, 512 + 84);

            int tableOffset = (int)(partEntryLba * (ulong)SectorSize);
            int neededBytes = tableOffset + (int)(numEntries * entrySize);
            if (neededBytes > gptRaw.Length)
            {
                int totalSectors = (neededBytes + SectorSize - 1) / SectorSize;
                gptRaw = ReadSectors(0, totalSectors, ct);
            }

            var list = new List<GptPartition>();
            for (int i = 0; i < numEntries; i++)
            {
                int off = tableOffset + (i * (int)entrySize);
                if (off + 128 > gptRaw.Length) break;

                // Cek TypeGUID non-zero
                bool empty = true;
                for (int g = 0; g < 16; g++)
                    if (gptRaw[off + g] != 0) { empty = false; break; }
                if (empty) continue;

                ulong firstLba = BitConverter.ToUInt64(gptRaw, off + 32);
                ulong lastLba = BitConverter.ToUInt64(gptRaw, off + 40);

                string rawName = Encoding.Unicode.GetString(gptRaw, off + 56, 72);
                int nullIdx = rawName.IndexOf('\0');
                string name = (nullIdx >= 0 ? rawName[..nullIdx] : rawName).Trim();
                if (string.IsNullOrEmpty(name)) continue;

                bool isEfs = EfsPartitionNames.Contains(name);
                list.Add(new GptPartition(name, firstLba, lastLba, SectorSize, isEfs));
            }

            Log($"[GPT] Terbaca {list.Count} partisi. Partisi EFS ditemukan: {string.Join(", ", list.Where(p => p.IsEfsCritical).Select(p => p.Name))}");
            return list;
        }, ct);
    }

    public async Task BackupPartitionAsync(
        GptPartition part,
        string outputPath,
        Action<ulong, ulong>? onProgress,
        CancellationToken ct)
    {
        EnsureReady();
        await Task.Run(() =>
        {
            Log($"[EDL BACKUP] Membaca partisi '{part.Name}' (LBA {part.FirstLba}, {part.SectorCount} sektor / {part.SizeKb:F1} KB)...");
            const int chunkSectors = 64; // 32 KB per paket baca agar stabil di SerialPort Windows
            ulong done = 0;

            using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
            while (done < part.SectorCount)
            {
                ct.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min((ulong)chunkSectors, part.SectorCount - done);
                byte[] data = ReadSectors(part.FirstLba + done, toRead, ct);
                fs.Write(data, 0, data.Length);
                done += (ulong)toRead;
                onProgress?.Invoke(done, part.SectorCount);
            }

            fs.Flush();
        }, ct);

        var fi = new FileInfo(outputPath);
        if (!fi.Exists || (ulong)fi.Length != part.SizeBytes)
            throw new IOException($"Verifikasi ukuran backup '{part.Name}' gagal (dapat {fi.Length}, harusnya {part.SizeBytes} bytes).");

        Log($"[EDL BACKUP OK] '{part.Name}' tersimpan ({fi.Length:N0} bytes) -> {outputPath}");
    }

    public async Task RestorePartitionAsync(
        GptPartition part,
        string inputPath,
        Action<ulong, ulong>? onProgress,
        CancellationToken ct)
    {
        EnsureReady();
        var fi = new FileInfo(inputPath);
        if (!fi.Exists || fi.Length == 0)
            throw new FileNotFoundException("File backup .bin tidak valid atau kosong.", inputPath);
        if ((ulong)fi.Length > part.SizeBytes)
            throw new InvalidOperationException($"Ukuran file ({fi.Length} bytes) melebihi kapasitas partisi '{part.Name}' ({part.SizeBytes} bytes).");

        await Task.Run(() =>
        {
            Log($"[EDL RESTORE] Menulis '{inputPath}' ke partisi '{part.Name}' (LBA {part.FirstLba})...");
            int maxSectorsPerWrite = Math.Max(1, MaxPayloadBytes / SectorSize);
            int chunkSectors = Math.Min(32, maxSectorsPerWrite);

            using var fs = new FileStream(inputPath, FileMode.Open, FileAccess.Read);
            ulong totalSectors = ((ulong)fi.Length + (ulong)SectorSize - 1) / (ulong)SectorSize;
            ulong done = 0;

            while (done < totalSectors)
            {
                ct.ThrowIfCancellationRequested();
                int toWrite = (int)Math.Min((ulong)chunkSectors, totalSectors - done);
                var buf = new byte[toWrite * SectorSize];
                int read = fs.Read(buf, 0, buf.Length);
                if (read <= 0) break;

                ProgramSectors(part.FirstLba + done, toWrite, buf, ct);
                done += (ulong)toWrite;
                onProgress?.Invoke(done, totalSectors);
            }
            Log($"[EDL RESTORE OK] Partisi '{part.Name}' selesai ditulis ({done} sektor).");
        }, ct);
    }

    public async Task ErasePartitionAsync(GptPartition part, CancellationToken ct)
    {
        EnsureReady();
        await Task.Run(() =>
        {
            Log($"[EDL ERASE] Menghapus partisi '{part.Name}' (LBA {part.FirstLba}, {part.SectorCount} sektor)...");
            string xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><data><erase SECTOR_SIZE_IN_BYTES=\"{SectorSize}\" physical_partition_number=\"0\" start_sector=\"{part.FirstLba}\" num_partition_sectors=\"{part.SectorCount}\" /></data>";
            WriteXml(xml);
            var resp = WaitForFirehoseResponse(15000, ct);
            string val = resp.Attribute("value")?.Value ?? "";
            if (!val.Equals("ACK", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Firehose <erase> pada '{part.Name}' ditolak (value={val}).");

            Log($"[EDL ERASE OK] Partisi '{part.Name}' berhasil dikosongkan.");
        }, ct);
    }

    public async Task ResetDeviceAsync(CancellationToken ct)
    {
        EnsureReady();
        await Task.Run(() =>
        {
            Log("[EDL REBOOT] Mengirim <power value=\"reset\" /> untuk reboot normal...");
            WriteXml("<?xml version=\"1.0\" encoding=\"UTF-8\" ?><data><power value=\"reset\" /></data>");
            try { WaitForFirehoseResponse(3000, ct); } catch { }
            Disconnect();
            Log("[EDL REBOOT] Perintah reboot terkirim. Tunggu HP menyala kembali ke Android.");
        }, ct);
    }

    private byte[] ReadSectors(ulong startSector, int numSectors, CancellationToken ct)
    {
        string xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><data><read SECTOR_SIZE_IN_BYTES=\"{SectorSize}\" physical_partition_number=\"0\" start_sector=\"{startSector}\" num_partition_sectors=\"{numSectors}\" /></data>";
        WriteXml(xml);

        var ack1 = WaitForFirehoseResponse(5000, ct);
        if (!string.Equals(ack1.Attribute("value")?.Value, "ACK", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Firehose <read> LBA {startSector} ditolak (NAK).");

        byte[] data = ReadExactBytes(numSectors * SectorSize, 10000, ct);

        var ack2 = WaitForFirehoseResponse(5000, ct);
        if (!string.Equals(ack2.Attribute("value")?.Value, "ACK", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Firehose <read> LBA {startSector} gagal pada konfirmasi akhir.");

        return data;
    }

    private void ProgramSectors(ulong startSector, int numSectors, byte[] data, CancellationToken ct)
    {
        string xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><data><program SECTOR_SIZE_IN_BYTES=\"{SectorSize}\" physical_partition_number=\"0\" start_sector=\"{startSector}\" num_partition_sectors=\"{numSectors}\" /></data>";
        WriteXml(xml);

        var ack1 = WaitForFirehoseResponse(5000, ct);
        if (!string.Equals(ack1.Attribute("value")?.Value, "ACK", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Firehose <program> LBA {startSector} ditolak (NAK).");

        WriteBytes(data);

        var ack2 = WaitForFirehoseResponse(10000, ct);
        if (!string.Equals(ack2.Attribute("value")?.Value, "ACK", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Firehose <program> LBA {startSector} gagal konfirmasi akhir.");
    }

    private XElement WaitForFirehoseResponse(int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            string xmlText = ReadNextXmlBlock((int)(timeoutMs - sw.ElapsedMilliseconds), ct);
            try
            {
                var doc = XDocument.Parse(xmlText);
                foreach (var logEl in doc.Descendants("log"))
                {
                    string? v = logEl.Attribute("value")?.Value;
                    if (!string.IsNullOrWhiteSpace(v)) Log($"  [FH-LOG] {v}");
                }
                var respEl = doc.Descendants("response").FirstOrDefault();
                if (respEl != null) return respEl;
            }
            catch (Exception ex)
            {
                Log($"[FH-WARN] Gagal parse XML: {ex.Message}");
            }
        }
        throw new TimeoutException("Timeout menunggu <response> dari Firehose.");
    }

    private string ReadNextXmlBlock(int timeoutMs, CancellationToken ct)
    {
        byte[] endTag = Encoding.ASCII.GetBytes("</data>");
        var sw = Stopwatch.StartNew();
        var temp = new byte[4096];

        while (sw.ElapsedMilliseconds < Math.Max(timeoutMs, 500))
        {
            ct.ThrowIfCancellationRequested();

            int endIdx = IndexOfBytes(_rxBuf, endTag);
            if (endIdx >= 0)
            {
                int blockEnd = endIdx + endTag.Length;
                int startIdx = IndexOfXmlStart(_rxBuf, blockEnd);
                int extractStart = startIdx >= 0 ? startIdx : 0;
                int extractLen = blockEnd - extractStart;

                byte[] slice = new byte[extractLen];
                _rxBuf.CopyTo(extractStart, slice, 0, extractLen);
                _rxBuf.RemoveRange(0, blockEnd);

                // Bersihkan whitespace / null terminator setelah </data> agar tidak mencemari rawmode binary berikutnya
                while (_rxBuf.Count > 0 && (_rxBuf[0] == 0x00 || _rxBuf[0] == 0x0D || _rxBuf[0] == 0x0A))
                {
                    if (Encoding.ASCII.GetString(slice).Contains("rawmode=\"true\"", StringComparison.OrdinalIgnoreCase))
                        break;
                    _rxBuf.RemoveAt(0);
                }

                return Encoding.UTF8.GetString(slice).Trim('\0', ' ', '\r', '\n');
            }

            try
            {
                _port!.ReadTimeout = 150;
                int n = _port.Read(temp, 0, temp.Length);
                for (int i = 0; i < n; i++) _rxBuf.Add(temp[i]);
            }
            catch (TimeoutException) { }
        }

        throw new TimeoutException("Timeout menunggu blok XML Firehose (</data>).");
    }

    private byte[] ReadExactBytes(int count, int timeoutMs, CancellationToken ct)
    {
        var result = new byte[count];
        int filled = 0;

        if (_rxBuf.Count > 0)
        {
            int take = Math.Min(_rxBuf.Count, count);
            _rxBuf.CopyTo(0, result, 0, take);
            _rxBuf.RemoveRange(0, take);
            filled += take;
        }

        var sw = Stopwatch.StartNew();
        while (filled < count)
        {
            ct.ThrowIfCancellationRequested();
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"Timeout baca {count} byte dari EDL (terbaca {filled}).");

            try
            {
                _port!.ReadTimeout = 200;
                int n = _port.Read(result, filled, count - filled);
                if (n > 0) filled += n;
            }
            catch (TimeoutException) { }
        }
        return result;
    }

    private void WriteXml(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        WriteBytes(bytes);
    }

    private void WriteBytes(byte[] data)
    {
        int offset = 0;
        const int chunk = 4096;
        while (offset < data.Length)
        {
            int len = Math.Min(chunk, data.Length - offset);
            _port!.Write(data, offset, len);
            offset += len;
        }
    }

    private static int IndexOfBytes(List<byte> haystack, byte[] needle)
    {
        int limit = haystack.Count - needle.Length;
        for (int i = 0; i <= limit; i++)
        {
            bool ok = true;
            for (int j = 0; j < needle.Length; j++)
                if (haystack[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    private static int IndexOfXmlStart(List<byte> buf, int maxPos)
    {
        byte[] tag1 = Encoding.ASCII.GetBytes("<?xml");
        byte[] tag2 = Encoding.ASCII.GetBytes("<data");
        int limit = Math.Min(buf.Count, maxPos);

        for (int i = 0; i <= limit - 5; i++)
        {
            if (MatchAt(buf, i, tag1) || MatchAt(buf, i, tag2)) return i;
        }
        return -1;
    }

    private static bool MatchAt(List<byte> buf, int pos, byte[] needle)
    {
        if (pos + needle.Length > buf.Count) return false;
        for (int j = 0; j < needle.Length; j++)
            if (buf[pos + j] != needle[j]) return false;
        return true;
    }

    private void EnsureReady()
    {
        if (_port == null || !_port.IsOpen || !IsFirehoseReady)
            throw new InvalidOperationException("EDL Firehose belum diinisialisasi. Klik '1. Init Sahara + Baca GPT' dulu.");
    }

    public void Disconnect()
    {
        IsFirehoseReady = false;
        _rxBuf.Clear();
        if (_port != null)
        {
            try
            {
                if (_port.IsOpen) _port.Close();
                _port.Dispose();
            }
            catch { }
            _port = null;
        }
    }

    private void Log(string msg) => OnLog?.Invoke(msg);

    public void Dispose() => Disconnect();
}
