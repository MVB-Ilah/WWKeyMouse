# Đóng gói WWKeyMouse, máy dùng không cần cài .NET:
#   artifacts\WWKeyMouse\                          lõi Native AOT + cửa sổ cài đặt WPF self-contained (một file, KHÔNG nén)
#                                                  + vài DLL native của WPF
#   artifacts\WWKeyMouse-<v>-win-x64-portable.zip  thư mục trên, giải nén là chạy
#   artifacts\WWKeyMouse-<v>-setup.exe             bộ cài Inno vào %LOCALAPPDATA%\Programs (bỏ qua bằng -NoInstaller)
# Không exe nào ghi ra exe khác lúc chạy, Settings không tự giải nén DLL ra %TEMP%: "exe thả exe" và bản nén tự
# bung là hai dáng dropper/packer phần mềm diệt virus soi mạnh nhất (bản một file cũ dính cả hai).
#   -Release <thư mục>: chép zip + setup sang đó (vd release-desktop\ hay desktop-apps của Hub), gỡ bản cũ của app này.
param(
    [string]$Out = (Join-Path $PSScriptRoot '..\artifacts\WWKeyMouse'),
    [string]$Release,
    [switch]$NoInstaller
)
$ErrorActionPreference = 'Stop'
# Clone mới (vd máy build GitHub Actions) chưa có artifacts\.
$artifacts = (New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot '..\artifacts')).FullName

# ILCompiler tìm link.exe qua vswhere nhưng không tự thêm thư mục của nó vào PATH.
$vsInstaller = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
if (Test-Path $vsInstaller) { $env:PATH = "$vsInstaller;$env:PATH" }

# Lõi chạy từ $Out giữ khoá exe. Người dùng điều khiển máy bằng chính app này, nên build xong bật lại đúng cái đã tắt.
# Lõi quyền admin (tác vụ lúc đăng nhập) không dừng được bằng Stop-Process từ quyền thường - dừng qua tác vụ.
New-Item -ItemType Directory -Force $Out | Out-Null
$outFull = (Resolve-Path $Out).Path
# Tác vụ trỏ tới bản ở chỗ khác (bản cài, repo khác) thì không khoá file ở đây - đừng làm người dùng mất chuột vô cớ.
$task = Get-ScheduledTask -TaskName WWKeyMouse -ErrorAction SilentlyContinue
$taskWasRunning = $task -and $task.State -eq 'Running' -and
    [bool]($task.Actions | Where-Object { $_.Execute -and $_.Execute.Trim('"').StartsWith($outFull, 'OrdinalIgnoreCase') })
if ($taskWasRunning) { Stop-ScheduledTask -TaskName WWKeyMouse }
# Chỉ dừng tiến trình chạy từ $Out: bản ở chỗ khác (vd máy chủ MCP của agent) không khoá file ở đây.
$mine = @(Get-Process WWKeyMouse* -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($outFull, 'OrdinalIgnoreCase') })
$coreWasRunning = [bool]($mine | Where-Object { $_.ProcessName -eq 'WWKeyMouse' })
$mine | Stop-Process -Force
Start-Sleep -Milliseconds 800

Get-ChildItem $Out | Remove-Item -Recurse -Force
dotnet publish (Join-Path $PSScriptRoot '..\WWKeyMouse.Settings\WWKeyMouse.Settings.csproj') -c Release -r win-x64 -o $Out `
    --self-contained true -p:PublishSingleFile=true
if ($LASTEXITCODE) { exit $LASTEXITCODE }
dotnet publish (Join-Path $PSScriptRoot 'WWKeyMouse.csproj') -c Release -o $Out
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Get-ChildItem $Out -Filter *.pdb | Remove-Item

$exe = Get-Item (Join-Path $Out 'WWKeyMouse.exe')
$v = $exe.VersionInfo
$ver = "$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart)"
$size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Xong: {0} ({1:N1} MB, lõi {2:N1} MB)" -f $outFull, ($size / 1MB), ($exe.Length / 1MB))

$zip = Join-Path $artifacts "WWKeyMouse-$ver-win-x64-portable.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression.FileSystem
# includeBaseDirectory: giải nén ra thư mục WWKeyMouse\ chứ không rải file ra chỗ đang đứng.
[IO.Compression.ZipFile]::CreateFromDirectory($outFull, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
Write-Host ("Zip: {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))

$setup = $null
if (-not $NoInstaller) {
    # Máy chưa cài Inno Setup (kể cả máy build GitHub Actions) thì lấy ISCC từ gói NuGet.
    $innoVer = '6.7.3'
    $iscc = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path $artifacts ".tools\innosetup-$innoVer\tools\ISCC.exe")
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) {
        $toolDir = Join-Path $artifacts ".tools\innosetup-$innoVer"
        New-Item -ItemType Directory -Force $toolDir | Out-Null
        $nupkg = Join-Path $toolDir 'package.zip'
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing "https://www.nuget.org/api/v2/package/Tools.InnoSetup/$innoVer" -OutFile $nupkg
        Expand-Archive $nupkg $toolDir -Force
        Remove-Item $nupkg
        $iscc = Join-Path $toolDir 'tools\ISCC.exe'
    }
    & $iscc /Q "/DAppVersion=$ver" (Join-Path $PSScriptRoot 'installer.iss')
    if ($LASTEXITCODE) { throw "ISCC thất bại (mã $LASTEXITCODE)." }
    $setup = Join-Path $artifacts "WWKeyMouse-$ver-setup.exe"
    Write-Host ("Bộ cài: {0} ({1:N1} MB)" -f $setup, ((Get-Item $setup).Length / 1MB))
}

if ($Release) {
    New-Item -ItemType Directory -Force $Release | Out-Null
    # Trang tải chỉ nên có một phiên bản mỗi loại gói. Bản portable .exe cũ có thể đang chạy (khoá file) - để lại, báo.
    Get-ChildItem $Release -File | Where-Object { $_.Name -like 'WWKeyMouse-*-portable.*' -or $_.Name -like 'WWKeyMouse-*-setup.exe' } |
        ForEach-Object {
            try { Remove-Item $_.FullName -Force } catch { Write-Warning "Không xoá được $($_.FullName) (đang chạy?)" }
        }
    Copy-Item $zip $Release -Force
    if ($setup) { Copy-Item $setup $Release -Force }
    Write-Host "Đã chép vào $Release"
}

if ($taskWasRunning) { Start-ScheduledTask -TaskName WWKeyMouse }
elseif ($coreWasRunning) { Start-Process $exe.FullName }
