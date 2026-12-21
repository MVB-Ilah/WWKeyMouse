namespace WWKeyMouse;

/// <summary>Ba kiểu gỡ trùng phím = ba bộ binding mẫu trên cùng một mô hình; nạp xong vẫn sửa tự do.</summary>
public static class Presets
{
    public static KeymapConfig Default() => Apply(new KeymapConfig(), ClickScheme.SeparateKeys);

    /// <summary>Thay bộ binding của <paramref name="config"/> bằng bộ mẫu; giữ nguyên các thiết lập khác.</summary>
    public static KeymapConfig Apply(KeymapConfig config, ClickScheme scheme)
    {
        config.Scheme = scheme;
        config.Bindings = Bindings(scheme);
        // Phím số phụ: NumLock là công tắc (như Mouse Keys) - bật NumLock là gõ số bình thường.
        if (scheme == ClickScheme.Numpad) config.ToggleMode = ToggleMode.NumLock;
        else if (config.ToggleMode == ToggleMode.NumLock) config.ToggleMode = ToggleMode.Toggle;
        return config;
    }

    /// <summary>Mẫu có bảng phím + cách bật/tắt trùng <paramref name="c"/> (Scheme có thể đã thành Tuỳ chỉnh), không có thì null.</summary>
    public static ClickScheme? MatchTemplate(KeymapConfig c)
    {
        string now = ConfigStore.Serialize(c);
        foreach (var s in (ClickScheme[])[ClickScheme.SeparateKeys, ClickScheme.ModifierArrow, ClickScheme.TwoModes, ClickScheme.Numpad])
        {
            var t = Apply(ConfigStore.Parse(now), s);
            t.Scheme = c.Scheme;
            if (ConfigStore.Serialize(t) == now) return s;
        }
        return null;
    }

    public static List<KeyBinding> Bindings(ClickScheme scheme)
    {
        if (scheme == ClickScheme.Numpad)
            return
            [
                B(MouseAction.MoveUp, "NumPad8"), B(MouseAction.MoveDown, "NumPad2"),
                B(MouseAction.MoveLeft, "NumPad4"), B(MouseAction.MoveRight, "NumPad6"),
                B(MouseAction.MoveUpLeft, "NumPad7"), B(MouseAction.MoveUpRight, "NumPad9"),
                B(MouseAction.MoveDownLeft, "NumPad1"), B(MouseAction.MoveDownRight, "NumPad3"),
                B(MouseAction.LeftButton, "NumPad5"), B(MouseAction.RightButton, "NumPad0"),
                B(MouseAction.MiddleButton, "Multiply"),
                B(MouseAction.ScrollUp, "Subtract"), B(MouseAction.ScrollDown, "Add"),
            ];

        List<KeyBinding> list =
        [
            B(MouseAction.MoveLeft, "Left", layer: scheme == ClickScheme.TwoModes ? Layer.Move : Layer.Any),
            B(MouseAction.MoveRight, "Right", layer: scheme == ClickScheme.TwoModes ? Layer.Move : Layer.Any),
            B(MouseAction.MoveUp, "Up", layer: scheme == ClickScheme.TwoModes ? Layer.Move : Layer.Any),
            B(MouseAction.MoveDown, "Down", layer: scheme == ClickScheme.TwoModes ? Layer.Move : Layer.Any),
        ];

        switch (scheme)
        {
            case ClickScheme.ModifierArrow:
                // Giữ Alt phải + ← = chuột trái, + → = chuột phải; vẫn giữ ← thì ↑↓→ kéo vùng chọn.
                list.Add(B(MouseAction.LeftButton, "Left", "RAlt"));
                list.Add(B(MouseAction.RightButton, "Right", "RAlt"));
                list.Add(B(MouseAction.ScrollUp, "Up", "RAlt"));
                list.Add(B(MouseAction.ScrollDown, "Down", "RAlt"));
                break;

            case ClickScheme.TwoModes:
                // Ctrl phải đổi lớp; ở lớp Click: ← chuột trái, → chuột phải, ↑↓ cuộn.
                list.Add(B(MouseAction.SwitchLayer, "RControl"));
                list.Add(B(MouseAction.LeftButton, "Left", layer: Layer.Click));
                list.Add(B(MouseAction.RightButton, "Right", layer: Layer.Click));
                list.Add(B(MouseAction.ScrollUp, "Up", layer: Layer.Click));
                list.Add(B(MouseAction.ScrollDown, "Down", layer: Layer.Click));
                break;

            default:
                list.Add(B(MouseAction.LeftButton, "RControl"));
                list.Add(B(MouseAction.RightButton, "Apps"));
                list.Add(B(MouseAction.ScrollUp, "PageUp"));
                list.Add(B(MouseAction.ScrollDown, "PageDown"));
                break;
        }
        return list;
    }

    private static KeyBinding B(MouseAction action, string key, string? modifier = null, Layer layer = Layer.Any) =>
        new() { Action = action, Key = key, Modifier = modifier, Layer = layer };
}
