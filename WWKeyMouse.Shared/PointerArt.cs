namespace WWKeyMouse;

/// <summary>
/// Con trỏ "vẽ được" cho cửa sổ phủ: Parsec/điều khiển từ xa không đưa con trỏ hệ thống vào video (máy
/// khách tự vẽ theo chuột của nó), nên di chuột bằng phím trên máy chủ là vô hình với người xem.
/// Mũi tên trắng viền đen, đầu nhọn ở pixel (0,0) để đặt cửa sổ đúng toạ độ con trỏ. Khử răng cưa 4×4.
/// </summary>
public static class PointerArt
{
    /// <summary>Mũi tên kiểu Windows trong hộp 20 đơn vị (đã chừa viền ở mép trái/trên).</summary>
    private static readonly (float X, float Y)[] Arrow =
        [(1, 1), (1, 17), (5, 13.2f), (8, 19), (10.4f, 18), (7.6f, 12.4f), (12.6f, 12.4f)];
    private const float Stroke = 1.3f;

    /// <summary>BGRA nhân trước alpha (đúng định dạng UpdateLayeredWindow), từ trên xuống.</summary>
    public static uint[] Render(int size)
    {
        var px = new uint[size * size];
        float k = 20f / size; // pixel → đơn vị mũi tên
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int white = 0, black = 0;
                for (int sy = 0; sy < 4; sy++)
                    for (int sx = 0; sx < 4; sx++)
                    {
                        float u = (x + (sx + 0.5f) / 4) * k, v = (y + (sy + 0.5f) / 4) * k;
                        bool inside = Inside(u, v);
                        float d = EdgeDistance(u, v);
                        if (inside && d >= Stroke) white++;
                        else if (inside || d < Stroke * 0.6f) black++;
                    }
                int n = white + black;
                if (n == 0) continue;
                uint a = (uint)(n * 255 / 16), c = (uint)(white * 255 / 16); // nhân trước alpha: kênh màu ≤ alpha
                px[y * size + x] = a << 24 | c << 16 | c << 8 | c;
            }
        return px;
    }

    private static bool Inside(float u, float v)
    {
        bool inside = false;
        for (int i = 0, j = Arrow.Length - 1; i < Arrow.Length; j = i++)
        {
            var (xi, yi) = Arrow[i];
            var (xj, yj) = Arrow[j];
            if ((yi > v) != (yj > v) && u < (xj - xi) * (v - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    private static float EdgeDistance(float u, float v)
    {
        float best = float.MaxValue;
        for (int i = 0, j = Arrow.Length - 1; i < Arrow.Length; j = i++)
        {
            var (ax, ay) = Arrow[j];
            var (bx, by) = Arrow[i];
            float dx = bx - ax, dy = by - ay;
            float t = Math.Clamp(((u - ax) * dx + (v - ay) * dy) / (dx * dx + dy * dy), 0, 1);
            float ex = ax + t * dx - u, ey = ay + t * dy - v;
            best = MathF.Min(best, MathF.Sqrt(ex * ex + ey * ey));
        }
        return best;
    }
}
