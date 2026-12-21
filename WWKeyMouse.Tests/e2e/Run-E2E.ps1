# Kiểm thử đầu-cuối WWKeyMouse trên máy thật: bơm phím bằng keybd_event, đo con trỏ/nút chuột/clipboard.
#
#   powershell -STA -ExecutionPolicy Bypass -File WWKeyMouse.Tests\e2e\Run-E2E.ps1 [-Dir artifacts\WWKeyMouse] [-SoakSeconds 60]
#
# Lõi chạy với --accept-injected (bình thường lõi bỏ qua phím do công cụ bơm vào). Cấu hình của người dùng
# (%APPDATA%\WWKeyMouse\keymap.json) được sao lưu trước và trả lại sau. Trong lúc chạy đừng chạm bàn phím/chuột.
param(
    [string]$Dir = (Join-Path $PSScriptRoot '..\..\artifacts\WWKeyMouse'),
    [int]$SoakSeconds = 60
)
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Chạy bằng powershell -STA (clipboard và UI Automation cần STA).' }

Add-Type -AssemblyName System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class W {
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
  /// Cửa sổ lõi còn trả lời (bỏ qua cửa sổ zombie của lõi từng treo).
  public static IntPtr LiveCore() { IntPtr h = IntPtr.Zero; UIntPtr r; while ((h = FindWindowEx(IntPtr.Zero, h, "WWKeyMouseCore", null)) != IntPtr.Zero) if (SendMessageTimeout(h, 0, UIntPtr.Zero, IntPtr.Zero, 2, 1000, out r) != IntPtr.Zero) return h; return IntPtr.Zero; }
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, UIntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr hProcess, uint flags);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, UIntPtr w, IntPtr l, uint f, uint t, out UIntPtr r);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public struct POINT { public int X, Y; }
  public struct RECT { public int L, T, R, B; }
  static bool Ext(byte vk) { return (vk >= 0x21 && vk <= 0x2E) || vk == 0xA3 || vk == 0xA5 || vk == 0x5D; }
  public static void Key(byte vk, bool down) { uint f = down ? 0u : 2u; if (Ext(vk)) f |= 1; keybd_event(vk, 0, f, UIntPtr.Zero); }
  public static void Tap(byte vk) { Key(vk, true); Key(vk, false); }
}
'@
[void][W]::SetProcessDPIAware()

$VK = @{ Left = 0x25; Up = 0x26; Right = 0x27; Down = 0x28; RCtrl = 0xA3; RAlt = 0xA5; Apps = 0x5D; Scroll = 0x91;
         PageUp = 0x21; F9 = 0x78; F8 = 0x77; LCtrl = 0xA2; LShift = 0xA0; End = 0x23; Home = 0x24; Enter = 0x0D; Space = 0x20; Escape = 0x1B }
$RELOAD = 0x8002

$core = Join-Path (Resolve-Path $Dir) 'WWKeyMouse.exe'
$form = Join-Path $PSScriptRoot 'TestForm.ps1'
$cfgPath = Join-Path $env:APPDATA 'WWKeyMouse\keymap.json'
$work = Join-Path $env:TEMP ('wwkm-e2e-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $work | Out-Null

$results = New-Object System.Collections.Generic.List[object]
function Check([string]$name, [bool]$ok, [string]$detail = '') {
    $results.Add([pscustomobject]@{ Test = $name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Detail = $detail })
    '{0,-58} {1}  {2}' -f $name, $(if ($ok) { 'PASS' } else { 'FAIL' }), $detail | Write-Host
}
function Pos { $p = New-Object W+POINT; [void][W]::GetCursorPos([ref]$p); $p }
function Btn([int]$vk) { ([W]::GetAsyncKeyState($vk) -band 0x8000) -ne 0 }
function Chord([byte]$mod, [byte]$key) { [W]::Key($mod, $true); [W]::Tap($key); [W]::Key($mod, $false) }
function Wait-Window([string]$title, [int]$ms = 8000) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $ms) { $h = [W]::FindWindow([NullString]::Value, $title); if ($h -ne [IntPtr]::Zero) { return $h }; Start-Sleep -Milliseconds 100 }
    throw "Không thấy cửa sổ '$title'"
}
function Focus([IntPtr]$h) {
    for ($i = 0; $i -lt 5; $i++) {
        [void][W]::SetForegroundWindow($h)
        Start-Sleep -Milliseconds 250
        if ([W]::GetForegroundWindow() -eq $h) { Start-Sleep -Milliseconds 250; return }
        # Windows chỉ cho đổi tiền cảnh khi tiến trình vừa có input - bấm thả Shift để có quyền đó.
        [W]::Tap($VK.LShift)
    }
    throw "Không đưa được cửa sổ $h lên trước"
}
function Center([IntPtr]$h, [double]$fx = 0.35, [double]$fy = 0.4) {
    $r = New-Object W+RECT; [void][W]::GetWindowRect($h, [ref]$r)
    [void][W]::SetCursorPos([int]($r.L + ($r.R - $r.L) * $fx), [int]($r.T + ($r.B - $r.T) * $fy))
    Start-Sleep -Milliseconds 150
}
function TapMoves([byte]$vk) { $a = Pos; [W]::Tap($vk); Start-Sleep -Milliseconds 150; $b = Pos; [pscustomobject]@{ dx = $b.X - $a.X; dy = $b.Y - $a.Y } }
function Clip { Start-Sleep -Milliseconds 150; Chord $VK.LCtrl 0x43; Start-Sleep -Milliseconds 300; [System.Windows.Forms.Clipboard]::GetText() }

# ── Cấu hình: luôn dựng từ bản mặc định của chính lõi rồi sửa ──
function B($action, $key, $modifier = $null, $layer = 'Any') {
    $o = [ordered]@{ action = $action; key = $key; layer = $layer }
    if ($modifier) { $o.modifier = $modifier }
    [pscustomobject]$o
}
function Set-Config([scriptblock]$mutate) {
    $c = $script:baseJson | ConvertFrom-Json
    & $mutate $c
    [IO.File]::WriteAllText($cfgPath, ($c | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding $false))
    [void][W]::PostMessage([W]::LiveCore(), $RELOAD, [UIntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 500
}
function Reset-Config { Set-Config {} }

$backup = if (Test-Path $cfgPath) { [IO.File]::ReadAllText($cfgPath) } else { $null }
$procs = New-Object System.Collections.Generic.List[object]
function Start-Form([string]$mode, [string]$title) {
    $p = Start-Process powershell -ArgumentList '-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-File', "`"$form`"", '-Mode', $mode, '-Title', $title -PassThru
    $procs.Add($p); $script:lastForm = $p
    Wait-Window $title
}

# Người dùng đang dùng lõi thay chuột ⇒ chạy lại cho họ sau khi test xong.
# Lõi người dùng có thể là bản portable đổi tên (WWKeyMouse-1.0.0-...) - nó giữ mutex nên phải dừng cả nó.
$wasRunning = Get-Process WWKeyMouse* -ErrorAction SilentlyContinue | Where-Object Name -ne 'WWKeyMouse.Settings' | Select-Object -First 1 -ExpandProperty Path
try {
    Get-Process WWKeyMouse* -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 300

    $text = Start-Form text 'wwkm-e2e-text'
    Focus $text; Center $text

    # ── Bộ gõ (EVKey/Unikey) - mốc khi CHƯA có lõi ──
    $ime = (Get-Process | Where-Object { $_.ProcessName -match 'unikey|evkey|openkey' } | Select-Object -First 1).ProcessName
    function TypeWord {
        Chord $VK.LCtrl $VK.End; [W]::Tap($VK.Enter)
        foreach ($c in 'VIEEJT'.ToCharArray()) { [W]::Tap([byte][char]$c); Start-Sleep -Milliseconds 30 }
        [W]::Tap($VK.Space); Start-Sleep -Milliseconds 200
        Chord $VK.LShift $VK.Home
        (Clip).Trim()
    }
    $typedBase = TypeWord

    Remove-Item $cfgPath -ErrorAction SilentlyContinue
    $coreProc = Start-Process $core '--accept-injected' -PassThru
    Start-Sleep -Milliseconds 1500
    # Ghim bước bấm 6px: các kiểm tra "dx=6" đo việc phím có tới lõi, không đo giá trị mặc định.
    $b = [IO.File]::ReadAllText($cfgPath) | ConvertFrom-Json; $b.tapStepPx = 6
    $script:baseJson = $b | ConvertTo-Json -Depth 6
    Reset-Config
    Focus $text; Center $text

    # ── 1. Cơ bản (kiểu phím click riêng) ──
    $m = TapMoves $VK.Right
    Check 'Bam tha -> = 1 buoc 6px' ($m.dx -eq 6 -and $m.dy -eq 0) "dx=$($m.dx) dy=$($m.dy)"

    $a = Pos; [W]::Key($VK.Down, $true); Start-Sleep -Milliseconds 700; [W]::Key($VK.Down, $false); Start-Sleep -Milliseconds 100; $b = Pos
    Check 'Giu xuong 700ms = chay lien tuc, tang toc' (($b.Y - $a.Y) -gt 150) "dy=$($b.Y - $a.Y)"
    Center $text

    # độ trễ: từ lúc bơm phím tới lúc con trỏ đổi chỗ
    $lat = foreach ($i in 1..10) {
        $a = Pos; $sw = [Diagnostics.Stopwatch]::StartNew(); [W]::Key($VK.Left, $true)
        while ((Pos).X -eq $a.X -and $sw.ElapsedMilliseconds -lt 300) { }
        $sw.Elapsed.TotalMilliseconds; [W]::Key($VK.Left, $false); Start-Sleep -Milliseconds 60
    }
    $latMax = ($lat | Measure-Object -Maximum).Maximum
    Check 'Do tre phim -> con tro < 20ms (10 lan)' ($latMax -lt 20) ('max={0:N2}ms tb={1:N2}ms' -f $latMax, ($lat | Measure-Object -Average).Average)

    [W]::Key($VK.RCtrl, $true); Start-Sleep -Milliseconds 100; $held = Btn 1
    [W]::Key($VK.RCtrl, $false); Start-Sleep -Milliseconds 100
    Check 'Giu Ctrl phai = giu chuot trai, tha = nha' ($held -and -not (Btn 1)) "held=$held"

    [W]::Key($VK.Apps, $true); Start-Sleep -Milliseconds 100; $rheld = Btn 2
    [W]::Key($VK.Apps, $false); Start-Sleep -Milliseconds 200; [W]::Tap($VK.Escape)   # đóng menu chuột phải
    Check 'Giu phim Menu = giu chuot phai' ($rheld -and -not (Btn 2)) "held=$rheld"

    Center $text; [System.Windows.Forms.Clipboard]::Clear(); Start-Sleep -Milliseconds 600
    [W]::Tap($VK.RCtrl); Start-Sleep -Milliseconds 50; [W]::Tap($VK.RCtrl); Start-Sleep -Milliseconds 300
    $clip = Clip
    Check 'Bam nhanh 2 lan = double-click chon 1 tu' ($clip.Trim() -eq 'alpha') "clip='$clip'"

    Center $text 0.2 0.6; [W]::Tap($VK.RCtrl); Start-Sleep -Milliseconds 800   # bỏ chọn ở dòng khác
    [System.Windows.Forms.Clipboard]::Clear()
    [W]::Key($VK.RCtrl, $true); Start-Sleep -Milliseconds 100
    [W]::Key($VK.Right, $true); Start-Sleep -Milliseconds 600; [W]::Key($VK.Right, $false)
    [W]::Key($VK.Down, $true); Start-Sleep -Milliseconds 300; [W]::Key($VK.Down, $false)
    Start-Sleep -Milliseconds 100; [W]::Key($VK.RCtrl, $false); Start-Sleep -Milliseconds 200
    $clip = Clip
    Check 'Giu Ctrl phai + -> + xuong = keo boi den nhieu dong' ($clip -match 'alpha alpha' -and $clip.Contains("`n")) "len=$($clip.Length)"

    # Hồi quy: giữ phím hướng (timer đang SendInput) rồi dồn phím đã gán - hook từng chạy lồng trong
    # SendInput và gọi SendInput lần nữa ⇒ lõi treo vĩnh viễn.
    Center $text 0.5 0.5
    $burst = @($VK.Down, $VK.Up, $VK.PageUp, $VK.Left)
    $sw = [Diagnostics.Stopwatch]::StartNew(); $n = 0
    [W]::Key($VK.Right, $true)
    while ($sw.ElapsedMilliseconds -lt 4000) {
        [W]::Tap([byte]$burst[$n % 4]); $n++
        if ($n % 25 -eq 0) { [W]::Key($VK.Right, $false); Center $text 0.5 0.5; [W]::Key($VK.Right, $true) }
        Start-Sleep -Milliseconds 3
    }
    [W]::Key($VK.Right, $false); Start-Sleep -Milliseconds 200
    $r = [UIntPtr]::Zero
    $alive = [W]::LiveCore() -ne [IntPtr]::Zero
    Center $text; $m = TapMoves $VK.Right
    Check "Giu phim huong + don $n phim khac 4s: loi khong treo" ($alive -and $m.dx -eq 6) "tra loi=$alive dx=$($m.dx)"
    Center $text
    $a = Pos; [W]::Tap($VK.PageUp); Start-Sleep -Milliseconds 150
    Check 'PageUp = cuon (con tro dung yen)' ((Pos).X -eq $a.X -and (Pos).Y -eq $a.Y)

    # tắt khi đang kéo ⇒ nút chuột phải được thả ngay
    [W]::Key($VK.RCtrl, $true); Start-Sleep -Milliseconds 100
    [W]::Tap($VK.Scroll); Start-Sleep -Milliseconds 200
    $releasedOnToggle = -not (Btn 1)
    [W]::Key($VK.RCtrl, $false); Start-Sleep -Milliseconds 100
    Check 'Tat che do khi dang giu chuot = tha chuot ngay' $releasedOnToggle
    $m = TapMoves $VK.Right
    Check 'Che do tat: -> khong di chuot' ($m.dx -eq 0)
    $typedOff = TypeWord
    [W]::Tap($VK.Scroll); Start-Sleep -Milliseconds 200
    $m = TapMoves $VK.Right
    Check 'Bat lai: -> di chuot' ($m.dx -eq 6) "dx=$($m.dx)"
    $typedOn = TypeWord
    Check "Bo go ($(if ($ime) { $ime } else { 'khong co' })): go chu nhu khi chua co loi" ($typedBase -eq $typedOff -and $typedBase -eq $typedOn) "goc='$typedBase' tat='$typedOff' bat='$typedOn'"
    Center $text

    # ── 2. Kiểu "phím bổ trợ + mũi tên" ──
    Set-Config { param($c) $c.scheme = 'ModifierArrow'; $c.bindings = @(
        (B MoveLeft Left), (B MoveRight Right), (B MoveUp Up), (B MoveDown Down),
        (B LeftButton Left RAlt), (B RightButton Right RAlt), (B ScrollUp Up RAlt), (B ScrollDown Down RAlt)) }
    Focus $text; Center $text
    $m = TapMoves $VK.Left
    Check 'Bo tro: <- mot minh = di chuot' ($m.dx -eq -6) "dx=$($m.dx)"
    [W]::Key($VK.RAlt, $true); [W]::Key($VK.Left, $true); Start-Sleep -Milliseconds 100
    $held = Btn 1; $a = Pos
    [W]::Key($VK.Right, $true); Start-Sleep -Milliseconds 100; [W]::Key($VK.Right, $false); $b = Pos
    $rightNotClicked = -not (Btn 2)
    [W]::Key($VK.Left, $false); [W]::Key($VK.RAlt, $false); Start-Sleep -Milliseconds 150
    Check 'Bo tro: Alt phai + <- = chuot trai; giu roi -> = keo' ($held -and ($b.X -gt $a.X) -and $rightNotClicked -and -not (Btn 1)) "held=$held dx=$($b.X - $a.X)"
    Check 'Bo tro: Alt phai khong lot vao app (khong mo menu)' ([W]::GetForegroundWindow() -eq $text)

    # ── 3. Kiểu "hai chế độ luân phiên" ──
    Set-Config { param($c) $c.scheme = 'TwoModes'; $c.bindings = @(
        (B MoveLeft Left $null Move), (B MoveRight Right $null Move), (B MoveUp Up $null Move), (B MoveDown Down $null Move),
        (B SwitchLayer RControl), (B LeftButton Left $null Click), (B RightButton Right $null Click),
        (B ScrollUp Up $null Click), (B ScrollDown Down $null Click)) }
    Focus $text; Center $text
    $m = TapMoves $VK.Left
    $moveLayer = $m.dx -eq -6
    [W]::Tap($VK.RCtrl); Start-Sleep -Milliseconds 100
    [W]::Key($VK.Left, $true); Start-Sleep -Milliseconds 100; $held = Btn 1
    $a = Pos; [W]::Key($VK.Down, $true); Start-Sleep -Milliseconds 100; [W]::Key($VK.Down, $false); $b = Pos
    [W]::Key($VK.Left, $false); Start-Sleep -Milliseconds 100
    [W]::Tap($VK.RCtrl); Start-Sleep -Milliseconds 100
    $m2 = TapMoves $VK.Left
    Check 'Hai lop: lop Di chuyen <- di chuot, lop Click <- = chuot trai' ($moveLayer -and $held -and -not (Btn 1) -and $m2.dx -eq -6) "held=$held"
    Check 'Hai lop: dang giu chuot o lop Click, xuong = keo' ($b.Y -gt $a.Y) "dy=$($b.Y - $a.Y)"

    # ── 3b. Phím số phụ theo NumLock (tắt = chuột, bật = gõ số) ──
    # Phím số phụ lúc NumLock tắt gửi mã Left/Home... KHÔNG cờ extended - khác cụm mũi tên riêng (W.Key gửi có extended).
    function NumLockOn { [Windows.Forms.Control]::IsKeyLocked([Windows.Forms.Keys]::NumLock) }
    function Set-NumLock([bool]$on) {
        if ((NumLockOn) -ne $on) { [W]::keybd_event(0x90, 0x45, 1, [UIntPtr]::Zero); [W]::keybd_event(0x90, 0x45, 3, [UIntPtr]::Zero); Start-Sleep -Milliseconds 200 }
    }
    function NumTap([byte]$vk, [byte]$scan) {
        $a = Pos; [W]::keybd_event($vk, $scan, 0, [UIntPtr]::Zero); [W]::keybd_event($vk, $scan, 2, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 150; $b = Pos; [pscustomobject]@{ dx = $b.X - $a.X; dy = $b.Y - $a.Y }
    }
    $numWas = NumLockOn
    try {
        Set-NumLock $true
        Set-Config { param($c) $c.scheme = 'Numpad'; $c.toggleMode = 'NumLock'; $c.bindings = @(
            (B MoveLeft NumPad4), (B MoveUpLeft NumPad7), (B LeftButton NumPad5)) }   # nạp lại lúc NumLock bật ⇒ lõi phải đọc đúng trạng thái
        Focus $text; Center $text
        $digit = NumTap 0x64 0x4B          # NumLock bật: phím số 4 = gõ số
        Set-NumLock $false                 # lõi thấy phím NumLock ⇒ chế độ chuột
        $num4 = NumTap 0x25 0x4B           # phím số 4 lúc NumLock tắt
        $num7 = NumTap 0x24 0x47           # phím số 7 lúc NumLock tắt = chéo lên trái
        $arrow = TapMoves $VK.Left         # cụm mũi tên riêng: không gán trong bộ này ⇒ không di chuột
        Set-NumLock $true
        $back = NumTap 0x64 0x4B           # bật lại NumLock ⇒ lại gõ số
    }
    finally { Set-NumLock $numWas }
    Check 'Phim so phu: NumLock bat = go so, khong di chuot' ($digit.dx -eq 0 -and $back.dx -eq 0) "dx=$($digit.dx)/$($back.dx)"
    Check 'Phim so phu: NumLock tat, so 4 = di trai' ($num4.dx -eq -6 -and $num4.dy -eq 0) "dx=$($num4.dx) dy=$($num4.dy)"
    Check 'Phim so phu: so 7 = cheo len trai' ($num7.dx -eq -6 -and $num7.dy -eq -6) "dx=$($num7.dx) dy=$($num7.dy)"
    Check 'Phim so phu: cum mui ten rieng khong bi bat' ($arrow.dx -eq 0) "dx=$($arrow.dx)"

    # ── 4. Luôn bật ──
    Set-Config { param($c) $c.toggleMode = 'AlwaysOn' }
    Focus $text; Center $text
    [W]::Tap($VK.Scroll); Start-Sleep -Milliseconds 150
    $m = TapMoves $VK.Right
    Check 'Luon bat: ScrollLock khong tat duoc' ($m.dx -eq 6) "dx=$($m.dx)"

    # ── 5. App loại trừ / chỉ bật / di chuyển tương đối ──
    Set-Config { param($c) $c.excludedApps = @('powershell') }
    Focus $text; Center $text
    $m = TapMoves $VK.Right
    Check 'Loai tru: o app bi loai tru, mui ten khong di chuot' ($m.dx -eq 0) "dx=$($m.dx)"

    Set-Config { param($c) $c.onlyApps = @('calc') }
    Focus $text; Center $text
    $m = TapMoves $VK.Right
    Check 'Chi bat o calc: o app khac mui ten khong di chuot' ($m.dx -eq 0) "dx=$($m.dx)"

    Set-Config { param($c) $c.onlyApps = @('powershell') }
    Focus $text; Center $text
    $m = TapMoves $VK.Right
    Check 'Chi bat o powershell: o dung app thi di chuot' ($m.dx -eq 6) "dx=$($m.dx)"

    Set-Config { param($c) $c.relativeMoveApps = @('powershell'); $c.tapStepPx = 20 }
    Focus $text; Center $text
    $m = TapMoves $VK.Right
    Check 'Tuong doi: van di chuot (delta qua gia toc chuot)' ($m.dx -gt 0 -and $m.dy -eq 0) "dx=$($m.dx)"

    # ── 6. Toàn màn hình + anti-cheat giả lập ──
    Set-Config { param($c) $c.pauseOnFullscreen = $true }
    $fs = Start-Form fullscreen 'wwkm-e2e-fs'
    Focus $fs; Start-Sleep -Milliseconds 400; Center $fs 0.5 0.5
    $m = TapMoves $VK.Right
    Check 'Tam dung o cua so toan man hinh (khi bat tuy chon)' ($m.dx -eq 0) "dx=$($m.dx)"
    Stop-Process $script:lastForm -Force
    Start-Sleep -Milliseconds 400
    Focus $text; Center $text
    $m = TapMoves $VK.Right
    Check 'Ra khoi toan man hinh: hoat dong lai' ($m.dx -eq 6) "dx=$($m.dx)"

    Reset-Config   # PauseOnFullscreen tắt, PauseOnAntiCheat bật (mặc định)
    $fake = Join-Path $work 'easyanticheat.exe'
    Copy-Item "$env:SystemRoot\System32\PING.EXE" $fake
    $fakeProc = Start-Process $fake '-n 120 127.0.0.1' -WindowStyle Hidden -PassThru
    $procs.Add($fakeProc)
    Start-Sleep -Milliseconds 300
    Focus $text; Center $text
    $m = TapMoves $VK.Right
    Check 'Anti-cheat chay + app thuong: van hoat dong' ($m.dx -eq 6) "dx=$($m.dx)"
    $fs = Start-Form fullscreen 'wwkm-e2e-fs2'
    Focus $fs; Start-Sleep -Milliseconds 600; Center $fs 0.5 0.5
    $m = TapMoves $VK.Right
    [W]::Tap($VK.Scroll); Start-Sleep -Milliseconds 150   # hook đã gỡ ⇒ ScrollLock cũng không tới lõi
    Check 'Anti-cheat + toan man hinh: go hook, mui ten khong di chuot' ($m.dx -eq 0) "dx=$($m.dx)"
    [W]::Tap($VK.Scroll); Start-Sleep -Milliseconds 100   # trả ScrollLock về như cũ
    Stop-Process $script:lastForm -Force
    Start-Sleep -Milliseconds 400
    Focus $text; Center $text
    $m = TapMoves $VK.Right
    Check 'Roi game: cai lai hook, hoat dong lai' ($m.dx -eq 6) "dx=$($m.dx)"
    Stop-Process $fakeProc -Force -ErrorAction SilentlyContinue

    # ── 7. Cửa sổ cài đặt ──
    Reset-Config
    Start-Process $core '--accept-injected'            # bản thứ hai ⇒ mở cửa sổ cài đặt của bản đang chạy rồi thoát
    $sw = [Diagnostics.Stopwatch]::StartNew()
    do { Start-Sleep -Milliseconds 200; $sp = Get-Process WWKeyMouse.Settings -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0 } while (-not $sp -and $sw.ElapsedMilliseconds -lt 10000)
    Check 'Chay exe lan 2 = mo cua so cai dat, khong chay 2 loi' ([bool]$sp -and @(Get-Process WWKeyMouse -ErrorAction SilentlyContinue | Where-Object { -not $_.HasExited }).Count -eq 1)
    $sh = $sp.MainWindowHandle
    Start-Sleep -Milliseconds 800
    $root = [Windows.Automation.AutomationElement]::FromHandle($sh)
    function Invoke-Ui([string]$name) {
        $cond = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $name
        $el = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
        if (-not $el) { throw "Không thấy nút '$name'" }
        $el.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 300
    }
    function SaveKeys { Chord $VK.LCtrl 0x53; Start-Sleep -Milliseconds 600 }
    function CfgToggle { ([IO.File]::ReadAllText($cfgPath) | ConvertFrom-Json).toggleKey }

    Focus $sh; Center $sh 0.5 0.5
    Invoke-Ui 'Gán phím bật tắt'
    $a = Pos; [W]::Tap($VK.Right); Start-Sleep -Milliseconds 200; $b = Pos
    Check 'Dang gan phim: loi tam ngung, -> toi duoc cua so cai dat' ($b.X -eq $a.X)
    SaveKeys
    Check 'Gan -> trung voi phim di chuot: Luu bi tu choi, file giu nguyen' ((CfgToggle) -eq 'Scroll') "toggleKey=$(CfgToggle)"
    Invoke-Ui 'Gán phím bật tắt'
    [W]::Tap($VK.F9); Start-Sleep -Milliseconds 200
    SaveKeys
    Check 'Gan F9 + Ctrl+S: luu vao file' ((CfgToggle) -eq 'F9') "toggleKey=$(CfgToggle)"
    Focus $text; Center $text
    [W]::Tap($VK.F9); Start-Sleep -Milliseconds 150
    $m = TapMoves $VK.Right
    [W]::Tap($VK.F9); Start-Sleep -Milliseconds 150
    $m2 = TapMoves $VK.Right
    Check 'Loi nap lai ngay: F9 tat roi bat' ($m.dx -eq 0 -and $m2.dx -eq 6) "tat dx=$($m.dx) bat dx=$($m2.dx)"

    function FileDialog([byte]$key, [string]$path) {
        Focus $sh
        Chord $VK.LCtrl $key
        $sw = [Diagnostics.Stopwatch]::StartNew()
        do { Start-Sleep -Milliseconds 200; $fg = [W]::GetForegroundWindow(); $sb = New-Object Text.StringBuilder 64; [void][W]::GetClassName($fg, $sb, 64) } while ($sb.ToString() -ne '#32770' -and $sw.ElapsedMilliseconds -lt 8000)
        Start-Sleep -Milliseconds 400
        # Dán chứ không gõ: bộ gõ tiếng Việt (Telex) biến "Users" thành "Úe" khi gõ.
        [System.Windows.Forms.Clipboard]::SetDataObject($path, $true, 20, 100)   # app khác có thể đang giữ clipboard
        # Mở trong thư mục đã có file thì tiêu điểm có thể nằm ở danh sách file ⇒ đặt vào ô tên file (Open=1148, Save=1001).
        if ([Windows.Automation.AutomationElement]::FocusedElement.Current.ClassName -ne 'Edit') {
            $dlg = [Windows.Automation.AutomationElement]::FromHandle($fg)
            foreach ($id in '1148', '1001') {
                $el = $dlg.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::AutomationIdProperty), $id))
                if ($el) { $el.SetFocus(); Start-Sleep -Milliseconds 200; break }
            }
        }
        Chord $VK.LCtrl 0x41; Chord $VK.LCtrl 0x56; Start-Sleep -Milliseconds 300
        [W]::Tap($VK.Enter); Start-Sleep -Milliseconds 1200
        if ([W]::GetForegroundWindow() -eq $fg) { [W]::Tap($VK.Escape); Start-Sleep -Milliseconds 300; [W]::Tap($VK.Escape); Check "Hop thoai file dong sau Enter ($(Split-Path $path -Leaf))" $false }
    }
    $exp = Join-Path $work 'export.json'
    FileDialog 0x45 $exp
    $expOk = (Test-Path $exp) -and (([IO.File]::ReadAllText($exp) | ConvertFrom-Json).toggleKey -eq 'F9')
    Check 'Ctrl+E xuat file cau hinh' $expOk

    $bad = Join-Path $work 'bad.json'; [IO.File]::WriteAllText($bad, '{ "toggleKey": ')
    $before = [IO.File]::ReadAllText($cfgPath)
    FileDialog 0x4F $bad
    Check 'Ctrl+O nhap file hong: bao loi, cau hinh giu nguyen' ([IO.File]::ReadAllText($cfgPath) -eq $before)

    $dup = Join-Path $work 'dup.json'
    $j = [IO.File]::ReadAllText($exp) | ConvertFrom-Json; $j.toggleKey = 'Left'
    [IO.File]::WriteAllText($dup, ($j | ConvertTo-Json -Depth 6))
    FileDialog 0x4F $dup
    Check 'Ctrl+O nhap file trung phim: tu choi' ([IO.File]::ReadAllText($cfgPath) -eq $before)

    $good = Join-Path $work 'good.json'
    $j = [IO.File]::ReadAllText($exp) | ConvertFrom-Json; $j.toggleKey = 'F8'
    [IO.File]::WriteAllText($good, ($j | ConvertTo-Json -Depth 6))
    FileDialog 0x4F $good
    Check 'Ctrl+O nhap file hop le: ap dung + luu' ((CfgToggle) -eq 'F8') "toggleKey=$(CfgToggle)"
    Focus $text; Center $text
    [W]::Tap($VK.F8); Start-Sleep -Milliseconds 150
    $m = TapMoves $VK.Right
    [W]::Tap($VK.F8); Start-Sleep -Milliseconds 150
    Check 'Sau khi nhap: F8 la phim bat/tat moi' ($m.dx -eq 0) "dx=$($m.dx)"
    Get-Process WWKeyMouse.Settings -ErrorAction SilentlyContinue | Stop-Process -Force
    Reset-Config
    Focus $text; Center $text

    # ── 8. Chạy dài: RAM, handle, GDI/USER object không tăng ──
    $coreProc.Refresh()
    $ram0 = $coreProc.PrivateMemorySize64; $h0 = $coreProc.HandleCount
    $gdi0 = [W]::GetGuiResources($coreProc.Handle, 0); $usr0 = [W]::GetGuiResources($coreProc.Handle, 1)
    $rnd = New-Object Random 42
    $dirs = @($VK.Left, $VK.Right, $VK.Up, $VK.Down)
    $sw = [Diagnostics.Stopwatch]::StartNew(); $ops = 0
    while ($sw.Elapsed.TotalSeconds -lt $SoakSeconds) {
        if ($ops % 15 -eq 0) { Center $text ($rnd.NextDouble() * 0.5 + 0.2) ($rnd.NextDouble() * 0.5 + 0.2) }
        $d = [byte]$dirs[$rnd.Next(4)]
        switch ($rnd.Next(5)) {
            0 { [W]::Key($d, $true); Start-Sleep -Milliseconds ($rnd.Next(50, 250)); [W]::Key($d, $false) }
            1 { [W]::Tap($VK.RCtrl) }
            2 { [W]::Key($VK.RCtrl, $true); [W]::Key($d, $true); Start-Sleep -Milliseconds 120; [W]::Key($d, $false); [W]::Key($VK.RCtrl, $false) }
            3 { [W]::Tap($VK.PageUp) }
            default { [W]::Tap($d) }
        }
        Start-Sleep -Milliseconds 20; $ops++
    }
    Start-Sleep -Milliseconds 500
    $coreProc.Refresh()
    $dRam = ($coreProc.PrivateMemorySize64 - $ram0) / 1MB; $dH = $coreProc.HandleCount - $h0
    $dGdi = [W]::GetGuiResources($coreProc.Handle, 0) - $gdi0; $dUsr = [W]::GetGuiResources($coreProc.Handle, 1) - $usr0
    Check "Chay dai ${SoakSeconds}s ($ops thao tac): RAM/handle/GDI khong ro ri" ($dRam -lt 2 -and $dH -lt 20 -and $dGdi -le 0 -and $dUsr -le 0) ('RAM {0:+0.00;-0.00}MB handle {1:+0;-0} GDI {2:+0;-0} USER {3:+0;-0}' -f $dRam, $dH, $dGdi, $dUsr)
    Check 'RAM rieng cua loi < 10 MB' ($coreProc.PrivateMemorySize64 -lt 10MB) ('{0:N1} MB (working set {1:N1} MB)' -f ($coreProc.PrivateMemorySize64 / 1MB), ($coreProc.WorkingSet64 / 1MB))
    Check 'Loi van song sau chay dai' (-not $coreProc.HasExited)

    # ── 9. Không kẹt phím / kẹt chuột ──
    $stuck = @(1, 2, 4, $VK.Left, $VK.Up, $VK.Right, $VK.Down, $VK.RCtrl, $VK.RAlt, $VK.Apps, $VK.LCtrl, $VK.LShift) | Where-Object { Btn $_ }
    Check 'Ket thuc: khong con phim/nut chuot nao bi ket' ($stuck.Count -eq 0) ($stuck -join ',')
}
finally {
    foreach ($k in @($VK.Left, $VK.Up, $VK.Right, $VK.Down, $VK.RCtrl, $VK.RAlt, $VK.LCtrl, $VK.LShift)) { if (Btn $k) { [W]::Key([byte]$k, $false) } }
    Get-Process WWKeyMouse* -ErrorAction SilentlyContinue | Stop-Process -Force
    foreach ($p in $procs) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    if ($null -ne $backup) { [IO.File]::WriteAllText($cfgPath, $backup, (New-Object Text.UTF8Encoding $false)) } else { Remove-Item $cfgPath -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 300
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    if ($wasRunning) { Start-Process $wasRunning }
}

$fail = @($results | Where-Object Result -eq 'FAIL').Count
Write-Host ''
Write-Host ("Tong: {0} PASS, {1} FAIL" -f ($results.Count - $fail), $fail)
exit $fail
