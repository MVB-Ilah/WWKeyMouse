namespace WWKeyMouse.Tests;

public sealed class RecordingOutput : IMouseOutput
{
    public List<string> Log { get; } = [];
    public void Move(int dx, int dy) => Log.Add($"move {dx},{dy}");
    public void Button(MouseButton button, bool down) => Log.Add($"{button} {(down ? "down" : "up")}");
    public void Wheel(int delta) => Log.Add($"wheel {delta}");
}

public class MouseEngineTests
{
    private const int Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28;
    private const int RControl = 0xA3, RAlt = 0xA5, Scroll = 0x91, A = 0x41;

    private static (MouseEngine, RecordingOutput) Make(ClickScheme scheme = ClickScheme.SeparateKeys)
    {
        var o = new RecordingOutput();
        var cfg = Presets.Apply(new KeymapConfig { TapStepPx = 5 }, scheme);
        return (new MouseEngine(o, cfg), o);
    }

    [Fact]
    public void TapArrow_MovesOneStep_NoClick()
    {
        var (e, o) = Make();
        Assert.True(e.OnKey(Left, true, 0));
        Assert.True(e.OnKey(Left, false, 50));
        Assert.Equal(["move -5,0"], o.Log);
    }

    [Fact]
    public void TapClickKey_DownThenUp_HoldKeepsDown()
    {
        var (e, o) = Make();
        e.OnKey(RControl, true, 0);
        e.OnKey(RControl, true, 30); // auto-repeat
        e.OnKey(RControl, true, 60);
        Assert.Equal(["Left down"], o.Log);
        e.OnKey(RControl, false, 500);
        Assert.Equal(["Left down", "Left up"], o.Log);
    }

    [Fact]
    public void HoldClick_PlusArrow_DragsSelection()
    {
        var (e, o) = Make();
        e.OnKey(RControl, true, 0);
        e.OnKey(Up, true, 10);
        e.OnKey(Up, false, 20);
        e.OnKey(RControl, false, 30);
        Assert.Equal(["Left down", "move 0,-5", "Left up"], o.Log);
    }

    [Fact]
    public void HoldArrow_AcceleratesAfterDelay()
    {
        var (e, o) = Make();
        e.OnKey(Right, true, 0);
        Assert.True(e.NeedsTick);
        for (long t = 16; t <= 1500; t += 16) e.Tick(t);
        e.OnKey(Right, false, 1500);
        Assert.False(e.NeedsTick);
        int total = o.Log.Skip(1).Sum(s => int.Parse(s.Split(' ')[1].Split(',')[0]));
        Assert.InRange(total, 400, new KeymapConfig().MaxSpeed * 3 / 2); // chạy nhưng không vượt 1,5s ở tốc độ tối đa
    }

    [Fact]
    public void ModifierArrow_ModifierPlusLeft_IsLeftClick_AndDragWithRight()
    {
        var (e, o) = Make(ClickScheme.ModifierArrow);
        Assert.True(e.OnKey(RAlt, true, 0)); // phím bổ trợ bị nuốt
        e.OnKey(Left, true, 10);
        e.OnKey(Right, true, 20); // đang giữ chuột trái ⇒ → là di chuyển, KHÔNG phải chuột phải
        e.OnKey(Right, false, 30);
        e.OnKey(Left, false, 40);
        Assert.True(e.OnKey(RAlt, false, 50));
        Assert.Equal(["Left down", "move 5,0", "Left up"], o.Log);

        o.Log.Clear();
        e.OnKey(Left, true, 100); // không giữ Alt phải ⇒ di chuyển
        e.OnKey(Left, false, 110);
        Assert.Equal(["move -5,0"], o.Log);
    }

    [Fact]
    public void TwoModes_LayerDecidesMeaningOfArrow()
    {
        var (e, o) = Make(ClickScheme.TwoModes);
        e.OnKey(Left, true, 0); e.OnKey(Left, false, 10);
        e.OnKey(RControl, true, 20); e.OnKey(RControl, false, 30);
        Assert.Equal(Layer.Click, e.CurrentLayer);
        e.OnKey(Left, true, 40); e.OnKey(Left, false, 50);
        Assert.Equal(["move -5,0", "Left down", "Left up"], o.Log);
    }

    [Fact]
    public void Disabled_PassesEverything()
    {
        var (e, o) = Make();
        Assert.True(e.OnKey(Scroll, true, 0));
        Assert.True(e.OnKey(Scroll, false, 10));
        Assert.False(e.Enabled);
        Assert.False(e.OnKey(Left, true, 20));
        Assert.False(e.OnKey(Left, false, 30));
        Assert.Empty(o.Log);
    }

    [Fact]
    public void UnboundKey_PassesThrough()
    {
        var (e, _) = Make();
        Assert.False(e.OnKey(A, true, 0));
        Assert.False(e.OnKey(A, false, 10));
    }

    [Fact]
    public void KeyUp_FollowsKeyDown_AcrossModeChange()
    {
        var (e, _) = Make();
        // down bị nuốt khi đang bật, tắt giữa chừng ⇒ up vẫn bị nuốt
        Assert.True(e.OnKey(Left, true, 0));
        e.SetEnabled(false);
        Assert.True(e.OnKey(Left, false, 10));

        // down lọt khi đang tắt, bật giữa chừng ⇒ up cũng lọt
        Assert.False(e.OnKey(Right, true, 20));
        e.SetEnabled(true);
        Assert.False(e.OnKey(Right, false, 30));
    }

    [Fact]
    public void PauseWhileHoldingButton_ReleasesIt()
    {
        var (e, o) = Make();
        e.OnKey(RControl, true, 0);
        e.SetPaused(true);
        Assert.Equal(["Left down", "Left up"], o.Log);
        Assert.True(e.OnKey(RControl, false, 10)); // up vẫn bị nuốt, không gửi thêm Up
        Assert.Equal(2, o.Log.Count);
    }

    [Fact]
    public void AlwaysOn_IgnoresToggle()
    {
        var o = new RecordingOutput();
        var cfg = Presets.Default();
        cfg.ToggleMode = ToggleMode.AlwaysOn;
        cfg.StartEnabled = false;
        var e = new MouseEngine(o, cfg);
        Assert.True(e.Enabled);
        e.SetEnabled(false);
        Assert.True(e.Enabled);
        Assert.False(e.OnKey(Scroll, true, 0)); // ScrollLock không còn là phím bật/tắt
    }
}

public class ConfigAndGuardTests
{
    private static readonly HashSet<string> AntiCheat = ["easyanticheat"];

    [Fact]
    public void Presets_AreValid()
    {
        foreach (var s in new[] { ClickScheme.SeparateKeys, ClickScheme.ModifierArrow, ClickScheme.TwoModes, ClickScheme.Numpad })
            Assert.Empty(ConfigStore.Validate(Presets.Apply(new KeymapConfig(), s)));
    }

    [Fact]
    public void Validate_RejectsDuplicateAndUnknownKeys()
    {
        var c = Presets.Default();
        c.Bindings.Add(new KeyBinding { Action = MouseAction.MiddleButton, Key = "Left" });
        c.Bindings.Add(new KeyBinding { Action = MouseAction.MiddleButton, Key = "Nope" });
        var errors = ConfigStore.Validate(c);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Json_RoundTrips()
    {
        var c = Presets.Apply(new KeymapConfig { ExcludedApps = ["excel"] }, ClickScheme.ModifierArrow);
        var back = ConfigStore.Parse(ConfigStore.Serialize(c));
        Assert.Equal(ConfigStore.Serialize(c), ConfigStore.Serialize(back));
        Assert.Contains("\"modifierArrow\"", ConfigStore.Serialize(c), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Guard_ExcludedAndOnlyLists()
    {
        var c = new KeymapConfig { ExcludedApps = ["EXCEL.EXE"] };
        Assert.Equal(PauseReason.Excluded, ConflictGuard.Evaluate(c, new("excel", false), AntiCheat, () => false));
        Assert.Equal(PauseReason.None, ConflictGuard.Evaluate(c, new("notepad", false), AntiCheat, () => false));

        c.OnlyApps = ["notepad"];
        Assert.Equal(PauseReason.NotInOnlyList, ConflictGuard.Evaluate(c, new("chrome", false), AntiCheat, () => false));
        Assert.Equal(PauseReason.None, ConflictGuard.Evaluate(c, new("WWKeyMouse.Settings", false), AntiCheat, () => false));
    }

    [Fact]
    public void Guard_AntiCheat_OnlyPausesWhenFullscreenOrForeground()
    {
        var c = new KeymapConfig();
        Assert.Equal(PauseReason.AntiCheat, ConflictGuard.Evaluate(c, new("EasyAntiCheat", false), AntiCheat, () => false));
        // Vanguard thường trực + app thường ⇒ vẫn chạy
        Assert.Equal(PauseReason.None, ConflictGuard.Evaluate(c, new("chrome", false), AntiCheat, () => true));
        Assert.Equal(PauseReason.AntiCheat, ConflictGuard.Evaluate(c, new("valorant", true), AntiCheat, () => true));
        // full-screen không anti-cheat ⇒ chỉ dừng khi bật PauseOnFullscreen
        Assert.Equal(PauseReason.None, ConflictGuard.Evaluate(c, new("vlc", true), AntiCheat, () => false));
        c.PauseOnFullscreen = true;
        Assert.Equal(PauseReason.Fullscreen, ConflictGuard.Evaluate(c, new("vlc", true), AntiCheat, () => false));
    }
}
