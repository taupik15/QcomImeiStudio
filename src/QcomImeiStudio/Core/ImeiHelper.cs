namespace QcomImeiStudio.Core;

public static class ImeiHelper
{
    public static char CalculateLuhnDigit(string imei14)
    {
        if (imei14.Length != 14 || !imei14.All(char.IsAsciiDigit))
            throw new ArgumentException("Masukkan tepat 14 digit angka untuk menghitung Luhn.");

        int sum = 0;
        for (int i = 0; i < 14; i++)
        {
            int d = imei14[i] - '0';
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
        }
        int check = (10 - (sum % 10)) % 10;
        return (char)('0' + check);
    }

    public static bool IsValidImei(string? imei)
    {
        if (string.IsNullOrWhiteSpace(imei) || imei.Length != 15 || !imei.All(char.IsAsciiDigit))
            return false;

        return imei[14] == CalculateLuhnDigit(imei[..14]);
    }

    /// <summary>
    /// Konversi 15 digit IMEI ke 9-byte BCD nibble-swapped Qualcomm NV 550 (3GPP TS 24.008).
    /// </summary>
    public static byte[] EncodeNv550(string imei, bool requireValidLuhn = true)
    {
        if (imei.Length != 15 || !imei.All(char.IsAsciiDigit))
            throw new ArgumentException("IMEI harus tepat 15 digit angka.");

        if (requireValidLuhn && !IsValidImei(imei))
            throw new ArgumentException("Digit ke-15 IMEI gagal validasi Luhn.");

        var b = new byte[9];
        b[0] = 0x08;
        b[1] = (byte)(((imei[0] - '0') << 4) | 0x0A);

        for (int i = 1; i < 15; i += 2)
        {
            int low = imei[i] - '0';
            int high = imei[i + 1] - '0';
            b[2 + ((i - 1) / 2)] = (byte)((high << 4) | low);
        }
        return b;
    }

    /// <summary>
    /// Decode 9-byte awal NV 550 menjadi string 15 digit IMEI.
    /// </summary>
    public static string? DecodeNv550(byte[] data)
    {
        if (data.Length < 9 || data[0] != 0x08 || (data[1] & 0x0F) != 0x0A)
            return null;

        var chars = new char[15];
        chars[0] = (char)('0' + ((data[1] >> 4) & 0x0F));

        int idx = 1;
        for (int i = 2; i < 9; i++)
        {
            int low = data[i] & 0x0F;
            int high = (data[i] >> 4) & 0x0F;
            if (low > 9 || high > 9) return null;
            chars[idx++] = (char)('0' + low);
            chars[idx++] = (char)('0' + high);
        }

        string result = new(chars);
        return result.All(char.IsAsciiDigit) ? result : null;
    }

    public static string ToHex(byte[] bytes, int maxBytes = 64)
    {
        int len = Math.Min(bytes.Length, maxBytes);
        string hex = BitConverter.ToString(bytes, 0, len).Replace("-", " ");
        return bytes.Length > maxBytes ? $"{hex} ... ({bytes.Length} bytes)" : hex;
    }
}
