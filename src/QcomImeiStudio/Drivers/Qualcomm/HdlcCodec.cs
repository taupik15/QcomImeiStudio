namespace QcomImeiStudio.Drivers.Qualcomm;

public static class HdlcCodec
{
    public const byte Flag = 0x7E;
    public const byte Escape = 0x7D;
    public const byte EscapeXor = 0x20;

    /// <summary>
    /// CRC-16/X-25 standar protokol Qualcomm DIAG (QCDM).
    /// </summary>
    public static ushort ComputeCrc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0
                    ? (ushort)((crc >> 1) ^ 0x8408)
                    : (ushort)(crc >> 1);
            }
        }
        return (ushort)(~crc & 0xFFFF);
    }

    public static byte[] Wrap(byte[] payload)
    {
        ushort crc = ComputeCrc16(payload);
        var raw = new byte[payload.Length + 2];
        Buffer.BlockCopy(payload, 0, raw, 0, payload.Length);
        raw[payload.Length] = (byte)(crc & 0xFF);
        raw[payload.Length + 1] = (byte)((crc >> 8) & 0xFF);

        var output = new List<byte>(raw.Length + 16);
        foreach (byte b in raw)
        {
            if (b == Flag || b == Escape)
            {
                output.Add(Escape);
                output.Add((byte)(b ^ EscapeXor));
            }
            else
            {
                output.Add(b);
            }
        }
        output.Add(Flag);
        return output.ToArray();
    }

    public static bool TryUnwrap(byte[] frame, out byte[] payload)
    {
        payload = Array.Empty<byte>();
        var unescaped = new List<byte>(frame.Length);
        bool escaping = false;

        foreach (byte b in frame)
        {
            if (b == Flag) continue;
            if (escaping)
            {
                unescaped.Add((byte)(b ^ EscapeXor));
                escaping = false;
            }
            else if (b == Escape)
            {
                escaping = true;
            }
            else
            {
                unescaped.Add(b);
            }
        }

        if (unescaped.Count < 3) return false;

        int dataLen = unescaped.Count - 2;
        var rawBytes = unescaped.ToArray();
        ushort receivedCrc = (ushort)(rawBytes[dataLen] | (rawBytes[dataLen + 1] << 8));
        ushort computedCrc = ComputeCrc16(rawBytes.AsSpan(0, dataLen));

        if (receivedCrc != computedCrc) return false;

        payload = new byte[dataLen];
        Buffer.BlockCopy(rawBytes, 0, payload, 0, dataLen);
        return true;
    }
}
