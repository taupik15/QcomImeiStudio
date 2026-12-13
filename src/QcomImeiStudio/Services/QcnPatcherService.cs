using System.Xml.Linq;
using QcomImeiStudio.Core;
using QcomImeiStudio.Drivers.Qualcomm;

namespace QcomImeiStudio.Services;

public record PatchReport(string OutputPath, int Sim1Matches, int Sim2Matches);

public static class QcnPatcherService
{
    public static PatchReport PatchFile(
        string inputPath,
        string oldImei1,
        string newImei1,
        string? oldImei2,
        string? newImei2)
    {
        if (!File.Exists(inputPath))
            throw new FileNotFoundException("File QCN/XQCN tidak ditemukan.", inputPath);

        if (!ImeiHelper.IsValidImei(newImei1))
            throw new ArgumentException("IMEI 1 Baru tidak valid (cek 15 digit & Luhn).");

        byte[] old1Bytes = ImeiHelper.EncodeNv550(oldImei1, requireValidLuhn: false);
        byte[] new1Bytes = ImeiHelper.EncodeNv550(newImei1, requireValidLuhn: true);

        byte[]? old2Bytes = null, new2Bytes = null;
        if (!string.IsNullOrWhiteSpace(oldImei2) && !string.IsNullOrWhiteSpace(newImei2))
        {
            if (!ImeiHelper.IsValidImei(newImei2))
                throw new ArgumentException("IMEI 2 Baru tidak valid (cek 15 digit & Luhn).");
            old2Bytes = ImeiHelper.EncodeNv550(oldImei2, requireValidLuhn: false);
            new2Bytes = ImeiHelper.EncodeNv550(newImei2, requireValidLuhn: true);
        }

        string ext = Path.GetExtension(inputPath).ToLowerInvariant();
        string dir = Path.GetDirectoryName(inputPath) ?? ".";
        string baseName = Path.GetFileNameWithoutExtension(inputPath);
        string outputPath = Path.Combine(dir, $"{baseName}_patched{ext}");

        if (ext == ".xqcn" || ext == ".xml")
        {
            return PatchXqcnXml(inputPath, outputPath, old1Bytes, new1Bytes, old2Bytes, new2Bytes);
        }

        return PatchBinaryQcn(inputPath, outputPath, old1Bytes, new1Bytes, old2Bytes, new2Bytes);
    }

    private static PatchReport PatchBinaryQcn(
        string inputPath,
        string outputPath,
        byte[] old1,
        byte[] new1,
        byte[]? old2,
        byte[]? new2)
    {
        byte[] buffer = File.ReadAllBytes(inputPath);
        int count1 = ReplaceByteSequence(buffer, old1, new1);
        int count2 = (old2 != null && new2 != null) ? ReplaceByteSequence(buffer, old2, new2) : 0;

        if (count1 == 0 && count2 == 0)
            throw new InvalidOperationException("Pola byte IMEI lama tidak ditemukan di file .qcn ini. Pastikan IMEI lama sudah benar.");

        File.WriteAllBytes(outputPath, buffer);
        return new PatchReport(outputPath, count1, count2);
    }

    private static PatchReport PatchXqcnXml(
        string inputPath,
        string outputPath,
        byte[] old1,
        byte[] new1,
        byte[]? old2,
        byte[]? new2)
    {
        var doc = XDocument.Load(inputPath);
        int count1 = 0, count2 = 0;

        foreach (var el in doc.Descendants("NvItem"))
        {
            string encoding = el.Attribute("encoding")?.Value?.ToLowerInvariant() ?? "dec";
            byte[] data = XqcnService.ParseByteStream(el.Value, encoding);
            if (data.Length < 9) continue;

            int c1 = ReplaceByteSequence(data, old1, new1);
            int c2 = (old2 != null && new2 != null) ? ReplaceByteSequence(data, old2, new2) : 0;

            if (c1 > 0 || c2 > 0)
            {
                count1 += c1;
                count2 += c2;
                el.Value = encoding == "hex"
                    ? string.Join(" ", data.Select(b => b.ToString("X2")))
                    : string.Join(",", data);
            }
        }

        if (count1 == 0 && count2 == 0)
            throw new InvalidOperationException("Pola IMEI lama tidak ditemukan di file .xqcn ini.");

        doc.Save(outputPath);
        return new PatchReport(outputPath, count1, count2);
    }

    private static int ReplaceByteSequence(byte[] haystack, byte[] needle, byte[] replacement)
    {
        int count = 0;
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }
            if (match)
            {
                Buffer.BlockCopy(replacement, 0, haystack, i, replacement.Length);
                count++;
                i += needle.Length - 1;
            }
        }
        return count;
    }
}
