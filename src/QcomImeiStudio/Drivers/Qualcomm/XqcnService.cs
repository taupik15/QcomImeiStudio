using System.Text.Json;
using System.Xml.Linq;
using QcomImeiStudio.Core;

namespace QcomImeiStudio.Drivers.Qualcomm;

public static class XqcnService
{
    private static readonly ushort[] QuickCriticalNvIds =
    {
        0, 10, 71, 441, 447, 453, 550, 553, 855, 946, 1877, 1878, 2954, 4678, 6828
    };

    public static string SaveMandatoryPreWriteBackup(
        string portName,
        string modemVersion,
        byte[]? sim1Raw,
        byte[]? sim2Raw)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "backups");
        Directory.CreateDirectory(dir);

        string fileName = $"prewrite_nv550_{DateTime.Now:yyyyMMdd_HHmmss}.json";
        string path = Path.Combine(dir, fileName);

        var snapshot = new
        {
            Timestamp = DateTime.Now.ToString("O"),
            Port = portName,
            ModemVersion = modemVersion,
            Sim1ImeiDecoded = sim1Raw != null ? ImeiHelper.DecodeNv550(sim1Raw) : null,
            Sim1Nv550Hex = sim1Raw != null ? Convert.ToHexString(sim1Raw) : null,
            Sim2ImeiDecoded = sim2Raw != null ? ImeiHelper.DecodeNv550(sim2Raw) : null,
            Sim2Nv550Hex = sim2Raw != null ? Convert.ToHexString(sim2Raw) : null
        };

        string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);

        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0)
            throw new IOException("Gagal menyimpan mandatory pre-write backup!");

        return path;
    }

    public static async Task<int> BackupToXqcnAsync(
        QcdmClient client,
        string outputPath,
        bool fullScan,
        Action<int, int> onProgress,
        Action<string> log,
        CancellationToken ct)
    {
        var itemsToRead = new List<ushort>();
        if (fullScan)
        {
            for (ushort id = 0; id <= 7000; id++) itemsToRead.Add(id);
        }
        else
        {
            itemsToRead.AddRange(QuickCriticalNvIds);
            for (ushort id = 0; id <= 600; id++)
                if (!itemsToRead.Contains(id)) itemsToRead.Add(id);
            itemsToRead.Sort();
        }

        var nvElements = new List<XElement>();
        int total = itemsToRead.Count;
        int savedCount = 0;

        await Task.Run(() =>
        {
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                ushort id = itemsToRead[i];

                var res = client.ReadNvItem(id, suppressHexLog: true);
                if (res.TransportOk && res.NvStatus == 0)
                {
                    string decStream = string.Join(",", res.Data);
                    nvElements.Add(new XElement("NvItem",
                        new XAttribute("id", id),
                        new XAttribute("subscriptionid", 0),
                        new XAttribute("name", id == 550 ? "NV_UE_IMEI_I" : $"NV_{id}"),
                        new XAttribute("mapping", "byteStream"),
                        new XAttribute("encoding", "dec"),
                        decStream));
                    savedCount++;
                }

                if (i % 10 == 0 || i == total - 1)
                    onProgress(i + 1, total);
            }

            var sim2 = client.ReadNvItemIndexed(550, 1);
            if (sim2.TransportOk && sim2.NvStatus == 0)
            {
                nvElements.Add(new XElement("NvItem",
                    new XAttribute("id", 550),
                    new XAttribute("subscriptionid", 1),
                    new XAttribute("name", "NV_UE_IMEI_I_SUB1"),
                    new XAttribute("mapping", "byteStream"),
                    new XAttribute("encoding", "dec"),
                    string.Join(",", sim2.Data)));
                savedCount++;
                log("[BACKUP] NV 550 SIM 2 (subscriptionid=1) ikut tersimpan.");
            }
        }, ct);

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("NvSource",
                new XElement("NvItemData", nvElements)));

        doc.Save(outputPath);
        log($"[BACKUP] Selesai! {savedCount} NV Item tersimpan ke: {outputPath}");
        return savedCount;
    }

    public static async Task<(int Success, int Failed)> RestoreFromXqcnAsync(
        QcdmClient client,
        string inputPath,
        Action<int, int> onProgress,
        Action<string> log,
        CancellationToken ct)
    {
        var doc = XDocument.Load(inputPath);
        var items = doc.Descendants("NvItem").ToList();
        if (items.Count == 0)
            throw new InvalidOperationException("File XQCN tidak berisi elemen <NvItem>.");

        client.UnlockSpc("000000");

        int ok = 0, fail = 0;
        int total = items.Count;

        await Task.Run(() =>
        {
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var el = items[i];
                if (!ushort.TryParse(el.Attribute("id")?.Value, out ushort id)) continue;
                ushort subId = ushort.TryParse(el.Attribute("subscriptionid")?.Value, out ushort s) ? s : (ushort)0;
                string encoding = el.Attribute("encoding")?.Value?.ToLowerInvariant() ?? "dec";

                byte[] data = ParseByteStream(el.Value, encoding);
                if (data.Length == 0) continue;

                NvResult res = subId == 0
                    ? client.WriteNvItem(id, data, suppressHexLog: true)
                    : client.WriteNvItemIndexed(id, subId, data);

                if (res.TransportOk && res.NvStatus == 0) ok++;
                else fail++;

                if (i % 5 == 0 || i == total - 1)
                    onProgress(i + 1, total);
            }
        }, ct);

        log($"[RESTORE] Selesai tulis NV: {ok} berhasil, {fail} dilewati/read-only.");
        await client.Efs2SyncAsync();
        return (ok, fail);
    }

    public static byte[] ParseByteStream(string rawText, string encoding)
    {
        var tokens = rawText.Split(new[] { ',', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var bytes = new List<byte>(tokens.Length);
        foreach (string t in tokens)
        {
            if (encoding == "hex")
            {
                if (byte.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out byte hb))
                    bytes.Add(hb);
            }
            else
            {
                if (byte.TryParse(t, out byte db))
                    bytes.Add(db);
            }
        }
        return bytes.ToArray();
    }
}
