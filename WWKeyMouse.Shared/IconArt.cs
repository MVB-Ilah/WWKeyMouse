namespace WWKeyMouse;

public enum IconState { On, Off, Paused }

/// <summary>
/// Icon của app: một phím bấm vuông (không bo góc, có gờ dưới như keycap) mang con trỏ chuột - "phím → chuột".
/// Bật = xanh đặc, tắt = viền xám rỗng, tạm dừng = cam đặc với dấu dừng. Vẽ bằng code, khử răng cưa 4×4,
/// để icon khay nét ở mọi DPI mà lõi AOT không cần GDI+; app.ico cũng sinh từ đây (<see cref="ToIco"/>).
/// </summary>
public static class IconArt
{
    private const uint Blue = 0x2563EB, BlueLip = 0x1E40AF, Amber = 0xD97706, AmberLip = 0x92400E, Grey = 0x8A8A8A, White = 0xFFFFFF;
    private const uint None = 0xFFFFFFFF;

    /// <summary>Con trỏ chuột không đuôi, toạ độ theo mặt phím (0..1).</summary>
    private static readonly (float U, float V)[] Pointer = [(0.285f, 0.10f), (0.285f, 0.90f), (0.48f, 0.70f), (0.80f, 0.70f)];

    /// <summary>ARGB không nhân trước alpha, từ trên xuống.</summary>
    public static uint[] Render(int size, IconState state)
    {
        var px = new uint[size * size];
        float m = MathF.Max(1, MathF.Round(size / 16f));          // lề quanh phím
        float line = MathF.Max(1, MathF.Round(size / 16f));       // độ dày viền (trạng thái tắt)
        float lip = state == IconState.Off ? 0 : MathF.Max(1, MathF.Round(size * 0.12f));
        float x0 = m, x1 = size - m, y0 = m, y1 = size - m, face = y1 - lip;

        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int n = 0; uint r = 0, g = 0, b = 0;
                for (int sy = 0; sy < 4; sy++)
                    for (int sx = 0; sx < 4; sx++)
                    {
                        float fx = x + (sx + 0.5f) / 4, fy = y + (sy + 0.5f) / 4;
                        uint c = ColorAt(fx, fy);
                        if (c == None) continue;
                        n++; r += (c >> 16) & 0xFF; g += (c >> 8) & 0xFF; b += c & 0xFF;
                    }
                if (n > 0) px[y * size + x] = (uint)(n * 255 / 16) << 24 | (r / (uint)n) << 16 | (g / (uint)n) << 8 | b / (uint)n;
            }
        return px;

        uint ColorAt(float fx, float fy)
        {
            if (fx < x0 || fx >= x1 || fy < y0 || fy >= y1) return None;
            float u = (fx - x0) / (x1 - x0), v = (fy - y0) / (face - y0);
            bool glyph = state == IconState.Paused
                ? v is >= 0.22f and < 0.78f && (u is >= 0.285f and < 0.43f || u is >= 0.57f and < 0.715f)
                : Inside(u, v);
            if (state == IconState.Off)
                return glyph || fx < x0 + line || fx >= x1 - line || fy < y0 + line || fy >= y1 - line ? Grey : None;
            if (glyph) return White;
            bool lipRow = fy >= face;
            return state == IconState.On ? (lipRow ? BlueLip : Blue) : (lipRow ? AmberLip : Amber);
        }
    }

    private static bool Inside(float u, float v)
    {
        bool inside = false;
        for (int i = 0, j = Pointer.Length - 1; i < Pointer.Length; j = i++)
        {
            var (ui, vi) = Pointer[i];
            var (uj, vj) = Pointer[j];
            if ((vi > v) != (vj > v) && u < (uj - ui) * (v - vi) / (vj - vi) + ui) inside = !inside;
        }
        return inside;
    }

    /// <summary>Tệp .ico nhiều cỡ (ảnh DIB 32-bit) - để sinh app.ico cho exe và cửa sổ cài đặt.</summary>
    public static byte[] ToIco(IconState state, params int[] sizes)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
        var images = sizes.Select(s => Dib(s, Render(s, state))).ToArray();
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
        return ms.ToArray();
    }

    private static byte[] Dib(int size, uint[] argb)
    {
        int maskStride = (size + 31) / 32 * 4;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(40); w.Write(size); w.Write(size * 2); w.Write((ushort)1); w.Write((ushort)32);
        w.Write(0); w.Write(size * size * 4 + maskStride * size); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = size - 1; y >= 0; y--)          // DIB từ dưới lên
            for (int x = 0; x < size; x++) w.Write(argb[y * size + x]);
        for (int y = size - 1; y >= 0; y--)
            for (int bx = 0; bx < maskStride; bx++)
            {
                byte bits = 0;
                for (int k = 0; k < 8; k++)
                {
                    int x = bx * 8 + k;
                    if (x < size && argb[y * size + x] >> 24 == 0) bits |= (byte)(0x80 >> k);
                }
                w.Write(bits);
            }
        return ms.ToArray();
    }
}
