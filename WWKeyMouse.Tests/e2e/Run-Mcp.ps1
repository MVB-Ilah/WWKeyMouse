# Kiểm thử WWKeyMouse.exe --mcp: nói JSON-RPC qua stdio như một agent thật (cần cửa sổ trên cùng KHÔNG chạy quyền admin).
# powershell -File Run-Mcp.ps1 -Exe ..\..\..\artifacts\WWKeyMouse\WWKeyMouse.exe
param([string]$Exe)
$ErrorActionPreference = 'Stop'
Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
[DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
public struct POINT { public int X, Y; }
public struct RECT { public int L, T, R, B; }
'@
$psi = New-Object Diagnostics.ProcessStartInfo $Exe, '--mcp'
$psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true
$psi.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
$p = [Diagnostics.Process]::Start($psi)
$in = New-Object IO.StreamWriter($p.StandardInput.BaseStream, [Text.UTF8Encoding]::new($false)); $in.AutoFlush = $true
$script:id = 0; $results = @()
function Rpc($method, $params) {
    $script:id++
    $in.WriteLine((@{ jsonrpc = '2.0'; id = $script:id; method = $method; params = $params } | ConvertTo-Json -Depth 10 -Compress))
    $line = $p.StandardOutput.ReadLine()
    $line | ConvertFrom-Json
}
function Tool($name, $arguments) { (Rpc 'tools/call' @{ name = $name; arguments = $arguments }).result }
function Check($name, $ok, $detail) { $script:results += [pscustomobject]@{ Test = $name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Detail = $detail } }
function Pos { $pt = New-Object W.U+POINT; [W.U]::GetCursorPos([ref]$pt) | Out-Null; $pt }

$init = Rpc 'initialize' @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 't'; version = '1' } }
Check 'initialize' ($init.result.protocolVersion -eq '2025-06-18' -and $init.result.serverInfo.name -eq 'wwkeymouse') $init.result.protocolVersion
$in.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')   # không được trả lời
$list = Rpc 'tools/list' @{}
Check 'tools/list (6 tools, sau notification khong lech)' ($list.id -eq 2 -and $list.result.tools.Count -eq 6) (($list.result.tools.name) -join ',')

$g = Tool 'get_cursor' @{}
$info = $g.content[0].text.Split("`n")[0] | ConvertFrom-Json
$real = Pos
Check 'get_cursor = GetCursorPos' ($info.x -eq $real.X -and $info.y -eq $real.Y -and $info.monitors.Count -ge 1) $g.content[0].text

# Notepad làm vùng an toàn cho thao tác nút
# Notepad Win11 là app Store: tiến trình Start-Process trả về chỉ là bộ khởi chạy ⇒ tìm cửa sổ mới theo tên.
$before = @(Get-Process notepad -ErrorAction SilentlyContinue).Id
Start-Process notepad; $np = $null
for ($i = 0; $i -lt 30 -and -not $np; $i++) { Start-Sleep -Milliseconds 200; $np = Get-Process notepad -ErrorAction SilentlyContinue | Where-Object { $_.Id -notin $before -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1 }
if (-not $np) { throw 'Khong mo duoc Notepad' }
$r = New-Object W.U+RECT; [W.U]::GetWindowRect($np.MainWindowHandle, [ref]$r) | Out-Null
[W.U]::SetForegroundWindow($np.MainWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300
if ($g.content[0].text -match 'WARNING') { Write-Warning 'Cua so tren cung chay quyen admin - Windows chan lenh chuot, cac bai di chuyen se FAIL.' }
$cx = [int](($r.L + $r.R) / 2); $cy = [int](($r.T + $r.B) / 2)

Tool 'move_mouse' @{ x = $cx; y = $cy } | Out-Null; $q = Pos
Check 'move_mouse tuyet doi' ([math]::Abs($q.X - $cx) -le 1 -and [math]::Abs($q.Y - $cy) -le 1) "($($q.X),$($q.Y)) muc tieu ($cx,$cy)"
Tool 'move_mouse' @{ x = 40; y = -20; relative = $true } | Out-Null; $q2 = Pos
Check 'move_mouse tuong doi' ([math]::Abs($q2.X - $cx - 40) -le 1 -and [math]::Abs($q2.Y - $cy + 20) -le 1) "($($q2.X),$($q2.Y))"

Tool 'mouse_button' @{ action = 'down'; x = $cx; y = $cy } | Out-Null; Start-Sleep -Milliseconds 50
$held = ([W.U]::GetAsyncKeyState(1) -band 0x8000) -ne 0
Tool 'mouse_button' @{ action = 'up' } | Out-Null; Start-Sleep -Milliseconds 50
$released = ([W.U]::GetAsyncKeyState(1) -band 0x8000) -eq 0
Check 'mouse_button down/up' ($held -and $released) "held=$held released=$released"

$c = Tool 'click' @{ x = $cx; y = $cy; count = 2 }
Check 'click double' (-not $c.isError -and ([W.U]::GetAsyncKeyState(1) -band 0x8000) -eq 0) $c.content[0].text
$d = Tool 'drag' @{ x = $cx + 60; y = $cy + 30 }; $q3 = Pos
Check 'drag: toi dich va tha nut' (-not $d.isError -and [math]::Abs($q3.X - $cx - 60) -le 1 -and ([W.U]::GetAsyncKeyState(1) -band 0x8000) -eq 0) $d.content[0].text
$s = Tool 'scroll' @{ clicks = -2 }
Check 'scroll' (-not $s.isError) $s.content[0].text

$e1 = Tool 'click' @{ button = 'side' }
Check 'loi: nut sai' ($e1.isError) $e1.content[0].text
$e2 = Tool 'move_mouse' @{ x = 5 }
Check 'loi: thieu y' ($e2.isError) $e2.content[0].text
$e3 = Tool 'click' @{ x = 'abc'; y = 1 }
Check 'loi: x khong phai so' ($e3.isError) $e3.content[0].text
$e4 = Rpc 'nope' @{}
Check 'loi: method la' ($e4.error.code -eq -32601) $e4.error.message
$in.WriteLine('{ hong'); $e5 = $p.StandardOutput.ReadLine() | ConvertFrom-Json
Check 'loi: JSON hong' ($e5.error.code -eq -32700 -and $null -eq $e5.id) $e5.error.message
$pg = Rpc 'ping' @{}
Check 'ping sau loi van song' ($null -ne $pg.result) ''

$in.Close(); $exited = $p.WaitForExit(3000)
Check 'stdin dong => thoat' $exited ''
Stop-Process -Id $np.Id -Force -ErrorAction SilentlyContinue
$results | Format-Table -AutoSize -Wrap | Out-String -Width 200
$fail = @($results | ? Result -eq 'FAIL').Count; "Tong: $($results.Count - $fail) PASS, $fail FAIL"; exit $fail
