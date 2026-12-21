namespace WWKeyMouse.Tests;

/// <summary>Các nhánh ít gặp của engine và cấu hình - mỗi bài một kịch bản có thể làm kẹt phím/chuột hoặc mất cấu hình.</summary>
public class EdgeCaseTests
{
    private const int Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28;
    private const int RControl = 0xA3, RAlt = 0xA5, Apps = 0x5D, PageUp = 0x21;

    private static (MouseEngine, RecordingOutput) Make(ClickScheme scheme = ClickScheme.SeparateKeys)
    {
        var o = new RecordingOutput();
        return (new MouseEngine(o, Presets.Apply(new KeymapConfig { TapStepPx = 5 }, scheme)), o);
    }

    [Fact]
    public void HoldScroll_RepeatsWheel_OnAutoRepeat()
    {
        var (e, o) = Make();
        e.OnKey(PageUp, true, 0);
        e.OnKey(PageUp, true, 30);
        e.OnKey(PageUp, true, 60);
        e.OnKey(PageUp, false, 90);
        Assert.Equal(["wheel 120", "wheel 120", "wheel 120"], o.Log);
    }

    [Fact]
    public void TwoClickKeys_SameButton_SecondIgnored_AndOnlyOwnerReleases()
    {
        var (e, o) = Make();
        var cfg = e.Config.Clone();
        cfg.Bindings.Add(new KeyBinding { Action = MouseAction.LeftButton, Key = "F12" });
        e.Configure(cfg);

        e.OnKey(RControl, true, 0);
        e.OnKey(0x7B, true, 10);   // F12 cũng là chuột trái - đã có phím giữ ⇒ bỏ qua
        e.OnKey(0x7B, false, 20);  // không phải chủ ⇒ KHÔNG được thả
        Assert.Equal(["Left down"], o.Log);
        e.OnKey(RControl, false, 30);
        Assert.Equal(["Left down", "Left up"], o.Log);
    }

    [Fact]
    public void LeftAndRightButtons_Independent()
    {
        var (e, o) = Make();
        e.OnKey(RControl, true, 0);
        e.OnKey(Apps, true, 10);
        e.OnKey(RControl, false, 20);
        e.OnKey(Apps, false, 30);
        Assert.Equal(["Left down", "Right down", "Left up", "Right up"], o.Log);
    }

    [Fact]
    public void Modifier_NotSwallowed_WhenDisabled()
    {
        var (e, _) = Make(ClickScheme.ModifierArrow);
        e.SetEnabled(false);
        Assert.False(e.OnKey(RAlt, true, 0));   // Alt phải phải tới app khi chế độ chuột tắt
        Assert.False(e.OnKey(RAlt, false, 10));
    }

    [Fact]
    public void SwitchLayer_RaisesEvents_AndDisableResetsToMoveLayer()
    {
        var (e, _) = Make(ClickScheme.TwoModes);
        var events = new List<EngineEvent>();
        e.StateChanged += events.Add;
        e.OnKey(RControl, true, 0); e.OnKey(RControl, false, 10);
        Assert.Equal(Layer.Click, e.CurrentLayer);
        e.SetEnabled(false);
        Assert.Equal(Layer.Move, e.CurrentLayer);
        Assert.Equal([EngineEvent.LayerClick, EngineEvent.Disabled], events);
    }

    [Fact]
    public void Suspended_PassesBoundKeys_AndReleasesHeldButton()
    {
        var (e, o) = Make();
        e.OnKey(RControl, true, 0);
        e.SetSuspended(true);
        Assert.Equal(["Left down", "Left up"], o.Log);
        Assert.False(e.OnKey(Left, true, 10)); // cửa sổ cài đặt đang gán phím ⇒ mũi tên phải tới được nó
        Assert.False(e.OnKey(Left, false, 20));
        Assert.False(e.NeedsTick);
    }

    [Fact]
    public void ResetKeyState_AfterLostKeyUp_NextPressIsNotAutoRepeat()
    {
        var (e, o) = Make();
        e.OnKey(Left, true, 0);    // key up của lần này bị lọt khi hook bị gỡ
        e.ResetKeyState();
        o.Log.Clear();
        Assert.True(e.OnKey(Left, true, 100));
        Assert.Equal(["move -5,0"], o.Log);
    }

    [Fact]
    public void Diagonal_IsNotFasterThanStraight()
    {
        var (e, o) = Make();
        e.OnKey(Right, true, 0);
        e.OnKey(Down, true, 0);
        for (long t = 16; t <= 1200; t += 16) e.Tick(t);
        var moves = o.Log.Skip(2).Select(s => s.Split(' ')[1].Split(',').Select(int.Parse).ToArray()).ToList();
        double diag = Math.Sqrt(Math.Pow(moves.Sum(m => m[0]), 2) + Math.Pow(moves.Sum(m => m[1]), 2));

        var (s, so) = Make();
        s.OnKey(Right, true, 0);
        for (long t = 16; t <= 1200; t += 16) s.Tick(t);
        int straight = so.Log.Skip(1).Sum(x => int.Parse(x.Split(' ')[1].Split(',')[0]));
        Assert.InRange(diag, straight * 0.9, straight * 1.1);
    }

    [Fact]
    public void TimerStall_DoesNotJump()
    {
        var (e, o) = Make();
        e.OnKey(Right, true, 0);
        e.Tick(1000);              // timer trễ 1 giây (máy bận) ⇒ không được nhảy cả giây đường
        int dx = int.Parse(o.Log[^1].Split(' ')[1].Split(',')[0]);
        Assert.InRange(dx, 1, new KeymapConfig().MaxSpeed / 10); // tối đa 100ms đường ở tốc độ tối đa
    }

    [Fact]
    public void Configure_WhileHolding_ReleasesButton()
    {
        var (e, o) = Make();
        e.OnKey(RControl, true, 0);
        e.Configure(Presets.Default());
        Assert.Equal(["Left down", "Left up"], o.Log);
        Assert.True(e.OnKey(RControl, false, 10)); // up vẫn bị nuốt (down đã bị nuốt)
    }

    [Theory]
    [InlineData("Left", 0x25)]
    [InlineData("rcontrol", 0xA3)]
    [InlineData("F24", 0x87)]
    [InlineData("NumPad7", 0x67)]
    [InlineData("VK_E5", 0xE5)]
    [InlineData("Nope", 0)]
    [InlineData("VK_100", 0)]
    public void VirtualKeys_Parse(string name, int vk) => Assert.Equal(vk, VirtualKeys.Parse(name));

    [Fact]
    public void VirtualKeys_RoundTrip_AllCodes()
    {
        for (int vk = 1; vk < 256; vk++)
            Assert.Equal(vk, VirtualKeys.Parse(VirtualKeys.NameOf(vk)));
        Assert.Equal(0xA0, VirtualKeys.Normalize(0x10));
        Assert.Equal(0xA2, VirtualKeys.Normalize(0x11));
        Assert.Equal(0xA4, VirtualKeys.Normalize(0x12));
    }

    [Fact]
    public void Validate_ToggleKeyConflict_AndSpeeds()
    {
        var c = Presets.Default();
        c.ToggleKey = "Left";
        c.MaxSpeed = 10;
        var errors = ConfigStore.Validate(c);
        Assert.Contains(errors, x => x.Contains("phím bật/tắt"));
        Assert.Contains(errors, x => x.Contains("Tốc độ"));
    }

    [Fact]
    public void LoadOrDefault_CorruptFile_IsNotOverwritten()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wwkm-test-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "keymap.json");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, "{ hỏng");
            var c = ConfigStore.LoadOrDefault(path);
            Assert.Equal(ClickScheme.SeparateKeys, c.Scheme);
            Assert.Equal("{ hỏng", File.ReadAllText(path)); // file người dùng còn nguyên để sửa tay
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void LoadOrDefault_Missing_CreatesDefault_AndSaveLeavesNoTemp()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wwkm-test-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "keymap.json");
        try
        {
            ConfigStore.LoadOrDefault(path);
            Assert.True(File.Exists(path));
            ConfigStore.Save(Presets.Apply(new KeymapConfig(), ClickScheme.TwoModes), path);
            Assert.Equal(ClickScheme.TwoModes, ConfigStore.LoadValidated(path).Scheme);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void LoadValidated_InvalidJson_ThrowsInvalidData()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not json");
            Assert.Throws<InvalidDataException>(() => ConfigStore.LoadValidated(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Guard_RelativeMove_PerApp()
    {
        var c = new KeymapConfig { RelativeMoveApps = ["game.exe"] };
        Assert.True(ConflictGuard.UseRelativeMove(c, @"C:\Games\Game.EXE"));
        Assert.False(ConflictGuard.UseRelativeMove(c, "notepad"));
        c.MoveMode = MoveMode.Relative;
        Assert.True(ConflictGuard.UseRelativeMove(c, "notepad"));
    }
}


public class NumpadTests
{
    private const int NumLock = 0x90, Num7 = 0x67, Num5 = 0x65, Num4 = 0x64, Left = 0x25, Home = 0x24, Clear = 0x0C;

    private static (MouseEngine, RecordingOutput) Make()
    {
        var o = new RecordingOutput();
        return (new MouseEngine(o, Presets.Apply(new KeymapConfig { TapStepPx = 5 }, ClickScheme.Numpad)), o);
    }

    [Fact]
    public void Preset_IsValid_AndUsesNumLockSwitch()
    {
        var c = Presets.Apply(new KeymapConfig(), ClickScheme.Numpad);
        Assert.Empty(ConfigStore.Validate(c));
        Assert.Equal(ToggleMode.NumLock, c.ToggleMode);
        Assert.Equal(ToggleMode.Toggle, Presets.Apply(c, ClickScheme.SeparateKeys).ToggleMode); // đổi bộ khác thì trả công tắc
    }

    [Fact]
    public void NumLockOff_NavCodesWithoutExtended_BecomeNumpad_ArrowClusterUntouched()
    {
        var (e, _) = Make();
        Assert.Equal(Num7, e.KeyFor(Home, extended: false));
        Assert.Equal(Num5, e.KeyFor(Clear, extended: false));
        Assert.Equal(Left, e.KeyFor(Left, extended: true));   // cụm mũi tên riêng
        var (arrows, _) = (new MouseEngine(new RecordingOutput(), Presets.Default()), 0);
        Assert.Equal(Left, arrows.KeyFor(Left, extended: false)); // không gán phím số phụ ⇒ giữ mã gốc
    }

    [Fact]
    public void NumLockKey_PassesThrough_AndFlipsMouseMode()
    {
        var (e, o) = Make();
        e.SetEnabled(false);                         // NumLock đang bật: gõ số
        Assert.False(e.OnKey(Num4, true, 0));        // số 4 tới app
        Assert.False(e.OnKey(Num4, false, 10));
        Assert.False(e.OnKey(NumLock, true, 20));    // NumLock không bị nuốt
        Assert.False(e.OnKey(NumLock, false, 30));
        Assert.True(e.Enabled);                      // NumLock tắt ⇒ chuột
        Assert.True(e.OnKey(Num4, true, 40));
        Assert.Equal(["move -5,0"], o.Log);
    }

    [Fact]
    public void Diagonal_TapMovesBothAxes_HoldMovesDiagonally_ReleaseStops()
    {
        var (e, o) = Make();
        e.SetEnabled(true);
        e.OnKey(Num7, true, 0);
        Assert.Equal("move -5,-5", o.Log[0]);
        for (long t = 16; t <= 600; t += 16) e.Tick(t);
        var moves = o.Log.Skip(1).Select(s => s.Split(' ')[1].Split(',').Select(int.Parse).ToArray()).ToList();
        Assert.True(moves.Sum(m => m[0]) < 0 && moves.Sum(m => m[0]) == moves.Sum(m => m[1]));
        e.OnKey(Num7, false, 610);
        Assert.False(e.NeedsTick);
    }
}

public class ProfileStoreTests
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("x:y")]
    public void ProfilePath_RejectsNamesThatAreNotFileNames(string name) =>
        Assert.Throws<ArgumentException>(() => ConfigStore.ProfilePath(name, "C:\\p"));

    [Fact]
    public void SaveThenList_RoundTrips_Sorted()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wwkm-prof-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Empty(ConfigStore.ListProfiles(dir));
            ConfigStore.Save(Presets.Apply(new KeymapConfig(), ClickScheme.Numpad), ConfigStore.ProfilePath(" Phím số ", dir));
            ConfigStore.Save(Presets.Default(), ConfigStore.ProfilePath("Game", dir));
            Assert.Equal(["Game", "Phím số"], ConfigStore.ListProfiles(dir));
            Assert.Equal(ToggleMode.NumLock, ConfigStore.LoadValidated(ConfigStore.ProfilePath("Phím số", dir)).ToggleMode);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void MatchProfile_FindsIdenticalSavedConfig_OnlyWhenEqual()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wwkm-prof-" + Guid.NewGuid().ToString("N"));
        try
        {
            var game = Presets.Default();
            game.MaxSpeed = 1234;
            ConfigStore.Save(game, ConfigStore.ProfilePath("Game", dir));
            ConfigStore.Save(Presets.Default(), ConfigStore.ProfilePath("Thường", dir));
            Assert.Equal("Game", ConfigStore.MatchProfile(ConfigStore.Parse(ConfigStore.Serialize(game)), dir));
            game.MaxSpeed = 1235;
            Assert.Null(ConfigStore.MatchProfile(game, dir));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void MatchTemplate_IgnoresSpeedsAndSchemeLabel_ButNotKeys()
    {
        var c = Presets.Apply(new KeymapConfig { MaxSpeed = 999 }, ClickScheme.Numpad);
        Assert.Equal(ClickScheme.Numpad, Presets.MatchTemplate(c));
        c.Scheme = ClickScheme.Custom; // sửa phím rồi trả lại như cũ
        Assert.Equal(ClickScheme.Numpad, Presets.MatchTemplate(c));
        c.Bindings[0].Key = "F12";
        Assert.Null(Presets.MatchTemplate(c));
        Assert.Equal(ClickScheme.SeparateKeys, Presets.MatchTemplate(Presets.Default()));
    }
}

public class InjectedKeysConfigTests
{
    [Fact]
    public void AcceptInjectedKeys_DefaultsOn_EvenForOldFiles()
    {
        Assert.True(new KeymapConfig().AcceptInjectedKeys);
        var old = ConfigStore.Parse("{ \"version\": 1, \"toggleKey\": \"Scroll\" }"); // file tạo trước khi có tuỳ chọn
        Assert.True(old.AcceptInjectedKeys);
        Assert.False(ConfigStore.Parse("{ \"acceptInjectedKeys\": false }").AcceptInjectedKeys);
    }
}
