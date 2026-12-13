using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace QcomImeiStudio.Drivers.Qualcomm;

public record Efs2EntryMeta(string Path, int EntryType, int Mode, int Size);

public static class Efs2Service
{
    private const byte SubsysEfs2 = 0x13;
    private const ushort CmdOpen = 0x0002;
    private const ushort CmdClose = 0x0003;
    private const ushort CmdRead = 0x0004;
    private const ushort CmdWrite = 0x0005;
    private const ushort CmdMkDir = 0x0006;
    private const ushort CmdOpenDir = 0x000B;
    private const ushort CmdReadDir = 0x000C;
    private const ushort CmdCloseDir = 0x000D;
    private const ushort CmdPutItem = 0x001B;
    private const ushort CmdGetItem = 0x001C;

    private const uint O_RDONLY = 0x0000;
    private const uint O_WRONLY = 0x0001;
    private const uint O_CREAT = 0x0040;
    private const uint O_TRUNC = 0x0200;

    /// <summary>
    /// Menyalin seluruh pohon file kalibrasi modem di `/nv/item_files` (termasuk item files) ke arsip .ZIP.
    /// </summary>
    public static async Task<(int FilesSaved, int DirsVisited, int Failed)> BackupEfs2TreeToZipAsync(
        QcdmClient client,
        string rootPath,
        string outputZipPath,
        Action<string> onStatus,
        Action<string> log,
        CancellationToken ct)
    {
        int filesSaved = 0;
        int dirsVisited = 0;
        int failed = 0;
        var manifest = new List<Efs2EntryMeta>();

        await Task.Run(() =>
        {
            if (File.Exists(outputZipPath)) File.Delete(outputZipPath);

            using var fs = new FileStream(outputZipPath, FileMode.Create, FileAccess.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

            var queue = new Queue<string>();
            queue.Enqueue(rootPath.TrimEnd('/'));
            var visited = new HashSet<string>(StringComparer.Ordinal);

            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = queue.Dequeue();
                if (string.IsNullOrEmpty(dir)) dir = "/";
                if (!visited.Add(dir)) continue;

                onStatus($"Scanning EFS2: {dir} (tersimpan: {filesSaved})");
                if (!TryOpenDir(client, dir, out uint dirp))
                {
                    failed++;
                    continue;
                }

                dirsVisited++;
                try
                {
                    int seq = 1;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!TryReadDir(client, dirp, seq++, out string name, out int entryType, out int mode, out int size))
                            break;

                        if (string.IsNullOrEmpty(name)) break;
                        if (name == "." || name == "..") continue;

                        string fullPath = dir == "/" ? $"/{name}" : $"{dir}/{name}";

                        if (entryType == 1) // Directory
                        {
                            queue.Enqueue(fullPath);
                        }
                        else if (entryType == 0 || entryType == 3) // Regular file or EFS Item file
                        {
                            byte[]? content = entryType == 3
                                ? ReadItemFile(client, fullPath, Math.Max(size, 512))
                                : ReadRegularFile(client, fullPath, size);

                            if (content == null && entryType == 0)
                            {
                                // Fallback: beberapa modem melaporkan item file sebagai tipe 0
                                content = ReadItemFile(client, fullPath, Math.Max(size, 512));
                                if (content != null) entryType = 3;
                            }

                            if (content != null)
                            {
                                string entryName = "efs" + fullPath;
                                var zipEntry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                                using var es = zipEntry.Open();
                                es.Write(content, 0, content.Length);

                                manifest.Add(new Efs2EntryMeta(fullPath, entryType, mode, content.Length));
                                filesSaved++;
                                if (filesSaved % 15 == 0)
                                    onStatus($"EFS2 Backup: {filesSaved} file tersimpan ({fullPath})");
                            }
                            else
                            {
                                failed++;
                            }
                        }
                    }
                }
                finally
                {
                    CloseDir(client, dirp);
                }
            }

            // Simpan manifest metadata (penting untuk membedakan regular file vs item file saat restore)
            var metaEntry = zip.CreateEntry("efs2_manifest.json", CompressionLevel.Optimal);
            using (var ms = metaEntry.Open())
            {
                var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Timestamp = DateTime.Now.ToString("O"),
                    RootPath = rootPath,
                    FilesCount = filesSaved,
                    Entries = manifest
                }, new JsonSerializerOptions { WriteIndented = true });
                ms.Write(jsonBytes, 0, jsonBytes.Length);
            }
        }, ct);

        log($"[EFS2 BACKUP] Selesai! {filesSaved} file dari {dirsVisited} folder tersimpan ({failed} dilewati) -> {outputZipPath}");
        return (filesSaved, dirsVisited, failed);
    }

    /// <summary>
    /// Memulihkan arsip EFS2 .ZIP kembali ke modem via EFS2 DIAG + EFS2 Sync.
    /// </summary>
    public static async Task<(int Restored, int Failed)> RestoreEfs2TreeFromZipAsync(
        QcdmClient client,
        string inputZipPath,
        Action<int, int> onProgress,
        Action<string> log,
        CancellationToken ct)
    {
        int restored = 0, failed = 0;
        client.UnlockSpc("000000");

        await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(inputZipPath);
            var manifestEntry = zip.GetEntry("efs2_manifest.json");
            List<Efs2EntryMeta> entries = new();

            if (manifestEntry != null)
            {
                using var stream = manifestEntry.Open();
                using var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.TryGetProperty("Entries", out var arr))
                {
                    entries = JsonSerializer.Deserialize<List<Efs2EntryMeta>>(arr.GetRawText()) ?? new();
                }
            }

            int total = entries.Count;
            if (total == 0)
                throw new InvalidOperationException("Manifest efs2_manifest.json tidak ditemukan atau kosong.");

            var createdDirs = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var meta = entries[i];
                var zipEntry = zip.GetEntry("efs" + meta.Path);
                if (zipEntry == null) { failed++; continue; }

                byte[] data;
                using (var es = zipEntry.Open())
                using (var ms = new MemoryStream())
                {
                    es.CopyTo(ms);
                    data = ms.ToArray();
                }

                EnsureParentDirs(client, meta.Path, createdDirs);

                bool ok = meta.EntryType == 3
                    ? WriteItemFile(client, meta.Path, data)
                    : WriteRegularFile(client, meta.Path, data);

                if (ok) restored++;
                else failed++;

                if (i % 5 == 0 || i == total - 1)
                    onProgress(i + 1, total);
            }
        }, ct);

        log($"[EFS2 RESTORE] Selesai: {restored} file berhasil dipulihkan, {failed} gagal/read-only.");
        await client.Efs2SyncAsync();
        return (restored, failed);
    }

    private static bool TryOpenDir(QcdmClient client, string path, out uint dirp)
    {
        dirp = 0;
        byte[] pathBytes = Encoding.ASCII.GetBytes(path + "\0");
        var req = new byte[4 + pathBytes.Length];
        req[0] = 0x4B; req[1] = SubsysEfs2;
        req[2] = (byte)(CmdOpenDir & 0xFF); req[3] = (byte)(CmdOpenDir >> 8);
        Buffer.BlockCopy(pathBytes, 0, req, 4, pathBytes.Length);

        var resp = client.SendDiagCommand(req, 1500, suppressHexLog: true);
        if (resp == null || resp.Length < 12 || resp[0] != 0x4B || resp[1] != SubsysEfs2) return false;
        dirp = BitConverter.ToUInt32(resp, 4);
        int errno = BitConverter.ToInt32(resp, 8);
        return errno == 0 && dirp != 0;
    }

    private static bool TryReadDir(QcdmClient client, uint dirp, int seqno, out string name, out int entryType, out int mode, out int size)
    {
        name = ""; entryType = 0; mode = 0; size = 0;
        var req = new byte[12];
        req[0] = 0x4B; req[1] = SubsysEfs2;
        req[2] = (byte)(CmdReadDir & 0xFF); req[3] = (byte)(CmdReadDir >> 8);
        Buffer.BlockCopy(BitConverter.GetBytes(dirp), 0, req, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(seqno), 0, req, 8, 4);

        var resp = client.SendDiagCommand(req, 1500, suppressHexLog: true);
        if (resp == null || resp.Length < 40 || resp[0] != 0x4B || resp[1] != SubsysEfs2) return false;

        int errno = BitConverter.ToInt32(resp, 12);
        if (errno != 0) return false;

        entryType = BitConverter.ToInt32(resp, 16);
        mode = BitConverter.ToInt32(resp, 20);
        size = BitConverter.ToInt32(resp, 24);

        int nameEnd = Array.IndexOf(resp, (byte)0, 40);
        if (nameEnd < 0) nameEnd = resp.Length;
        int nameLen = nameEnd - 40;
        if (nameLen <= 0) return false;

        name = Encoding.ASCII.GetString(resp, 40, nameLen);
        return true;
    }

    private static void CloseDir(QcdmClient client, uint dirp)
    {
        var req = new byte[8];
        req[0] = 0x4B; req[1] = SubsysEfs2;
        req[2] = (byte)(CmdCloseDir & 0xFF); req[3] = (byte)(CmdCloseDir >> 8);
        Buffer.BlockCopy(BitConverter.GetBytes(dirp), 0, req, 4, 4);
        client.SendDiagCommand(req, 1000, suppressHexLog: true);
    }

    private static byte[]? ReadItemFile(QcdmClient client, string path, int maxLen)
    {
        int reqDataLen = Math.Clamp(maxLen, 64, 16384);
        byte[] pathBytes = Encoding.ASCII.GetBytes(path + "\0");
        var req = new byte[14 + pathBytes.Length];
        req[0] = 0x4B; req[1] = SubsysEfs2;
        req[2] = (byte)(CmdGetItem & 0xFF); req[3] = (byte)(CmdGetItem >> 8);
        Buffer.BlockCopy(BitConverter.GetBytes((uint)reqDataLen), 0, req, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((uint)pathBytes.Length), 0, req, 8, 4);
        req[12] = 0x01; req[13] = 0x00; // sequence
        Buffer.BlockCopy(pathBytes, 0, req, 14, pathBytes.Length);

        var resp = client.SendDiagCommand(req, 1500, suppressHexLog: true);
        if (resp == null || resp.Length < 14 || resp[0] != 0x4B || resp[1] != SubsysEfs2) return null;

        int numBytes = BitConverter.ToInt32(resp, 4);
        int errno = BitConverter.ToInt32(resp, 8);
        if (errno != 0 || numBytes < 0 || resp.Length < 14 + numBytes) return null;

        var data = new byte[numBytes];
        Buffer.BlockCopy(resp, 14, data, 0, numBytes);
        return data;
    }

    private static bool WriteItemFile(QcdmClient client, string path, byte[] data)
    {
        byte[] pathBytes = Encoding.ASCII.GetBytes(path + "\0");
        var req = new byte[14 + data.Length + pathBytes.Length];
        req[0] = 0x4B; req[1] = SubsysEfs2;
        req[2] = (byte)(CmdPutItem & 0xFF); req[3] = (byte)(CmdPutItem >> 8);
        Buffer.BlockCopy(BitConverter.GetBytes((uint)data.Length), 0, req, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(O_CREAT | O_TRUNC | 0x01B6u), 0, req, 8, 4);
        req[12] = 0x01; req[13] = 0x00;
        Buffer.BlockCopy(data, 0, req, 14, data.Length);
        Buffer.BlockCopy(pathBytes, 0, req, 14 + data.Length, pathBytes.Length);

        var resp = client.SendDiagCommand(req, 1500, suppressHexLog: true);
        if (resp == null || resp.Length < 10 || resp[0] != 0x4B || resp[1] != SubsysEfs2) return false;
        int errno = BitConverter.ToInt32(resp, 6);
        return errno == 0;
    }

    private static byte[]? ReadRegularFile(QcdmClient client, string path, int expectedSize)
    {
        byte[] pathBytes = Encoding.ASCII.GetBytes(path + "\0");
        var openReq = new byte[12 + pathBytes.Length];
        openReq[0] = 0x4B; openReq[1] = SubsysEfs2;
        openReq[2] = (byte)(CmdOpen & 0xFF); openReq[3] = (byte)(CmdOpen >> 8);
        Buffer.BlockCopy(BitConverter.GetBytes(O_RDONLY), 0, openReq, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(0u), 0, openReq, 8, 4);
        Buffer.BlockCopy(pathBytes, 0, openReq, 12, pathBytes.Length);

        var openResp = client.SendDiagCommand(openReq, 1500, suppressHexLog: true);
        if (openResp == null || openResp.Length < 12 || openResp[0] != 0x4B || openResp[1] != SubsysEfs2) return null;

        int fd = BitConverter.ToInt32(openResp, 4);
        int openErr = BitConverter.ToInt32(openResp, 8);
        if (openErr != 0 || fd < 0) return null;

        try
        {
            using var ms = new MemoryStream(Math.Max(expectedSize, 256));
            uint offset = 0;
            const uint chunkSize = 512;

            while (true)
            {
                var readReq = new byte[16];
                readReq[0] = 0x4B; readReq[1] = SubsysEfs2;
                readReq[2] = (byte)(CmdRead & 0xFF); readReq[3] = (byte)(CmdRead >> 8);
                Buffer.BlockCopy(BitConverter.GetBytes(fd), 0, readReq, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(chunkSize), 0, readReq, 8, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(offset), 0, readReq, 12, 4);

                var readResp = client.SendDiagCommand(readReq, 1500, suppressHexLog: true);
                if (readResp == null || readResp.Length < 20) return null;

                int bytesRead = BitConverter.ToInt32(readResp, 12);
                int readErr = BitConverter.ToInt32(readResp, 16);
                if (readErr != 0 || bytesRead < 0) return null;
                if (bytesRead == 0) break;

                int avail = Math.Min(bytesRead, readResp.Length - 20);
                ms.Write(readResp, 20, avail);
                offset += (uint)avail;
                if (avail < chunkSize) break;
            }
            return ms.ToArray();
        }
        finally
        {
            var closeReq = new byte[8];
            closeReq[0] = 0x4B; closeReq[1] = SubsysEfs2;
            closeReq[2] = (byte)(CmdClose & 0xFF); closeReq[3] = (byte)(CmdClose >> 8);
            Buffer.BlockCopy(BitConverter.GetBytes(fd), 0, closeReq, 4, 4);
            client.SendDiagCommand(closeReq, 1000, suppressHexLog: true);
        }
    }

    private static bool WriteRegularFile(QcdmClient client, string path, byte[] data)
    {
        byte[] pathBytes = Encoding.ASCII.GetBytes(path + "\0");
        var openReq = new byte[12 + pathBytes.Length];
        openReq[0] = 0x4B; openReq[1] = SubsysEfs2;
        openReq[2] = (byte)(CmdOpen & 0xFF); openReq[3] = (byte)(CmdOpen >> 8);
        Buffer.BlockCopy(BitConverter.GetBytes(O_WRONLY | O_CREAT | O_TRUNC), 0, openReq, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(0x01B6u), 0, openReq, 8, 4);
        Buffer.BlockCopy(pathBytes, 0, openReq, 12, pathBytes.Length);

        var openResp = client.SendDiagCommand(openReq, 1500, suppressHexLog: true);
        if (openResp == null || openResp.Length < 12) return false;
        int fd = BitConverter.ToInt32(openResp, 4);
        int openErr = BitConverter.ToInt32(openResp, 8);
        if (openErr != 0 || fd < 0) return false;

        try
        {
            int offset = 0;
            const int chunkSize = 512;
            while (offset < data.Length)
            {
                int len = Math.Min(chunkSize, data.Length - offset);
                var wReq = new byte[12 + len];
                wReq[0] = 0x4B; wReq[1] = SubsysEfs2;
                wReq[2] = (byte)(CmdWrite & 0xFF); wReq[3] = (byte)(CmdWrite >> 8);
                Buffer.BlockCopy(BitConverter.GetBytes(fd), 0, wReq, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)offset), 0, wReq, 8, 4);
                Buffer.BlockCopy(data, offset, wReq, 12, len);

                var wResp = client.SendDiagCommand(wReq, 1500, suppressHexLog: true);
                if (wResp == null || wResp.Length < 20) return false;
                int wErr = BitConverter.ToInt32(wResp, 16);
                if (wErr != 0) return false;
                offset += len;
            }
            return true;
        }
        finally
        {
            var closeReq = new byte[8];
            closeReq[0] = 0x4B; closeReq[1] = SubsysEfs2;
            closeReq[2] = (byte)(CmdClose & 0xFF); closeReq[3] = (byte)(CmdClose >> 8);
            Buffer.BlockCopy(BitConverter.GetBytes(fd), 0, closeReq, 4, 4);
            client.SendDiagCommand(closeReq, 1000, suppressHexLog: true);
        }
    }

    private static void EnsureParentDirs(QcdmClient client, string fullPath, HashSet<string> createdDirs)
    {
        var parts = fullPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string current = "";
        for (int i = 0; i < parts.Length - 1; i++)
        {
            current += "/" + parts[i];
            if (!createdDirs.Add(current)) continue;

            byte[] pathBytes = Encoding.ASCII.GetBytes(current + "\0");
            var req = new byte[6 + pathBytes.Length];
            req[0] = 0x4B; req[1] = SubsysEfs2;
            req[2] = (byte)(CmdMkDir & 0xFF); req[3] = (byte)(CmdMkDir >> 8);
            req[4] = 0xFF; req[5] = 0x01; // 0777
            Buffer.BlockCopy(pathBytes, 0, req, 6, pathBytes.Length);
            client.SendDiagCommand(req, 1000, suppressHexLog: true);
        }
    }
}
