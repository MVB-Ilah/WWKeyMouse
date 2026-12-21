; Bộ cài WWKeyMouse - Inno Setup 6, dựng bởi publish.ps1 (đừng gọi ISCC tay: nó đọc artifacts\WWKeyMouse).
;
;   - Cài vào %LOCALAPPDATA%\Programs, PrivilegesRequired=lowest: không UAC, không đụng thư mục hệ thống.
;   - Chép nguyên thư mục publish (lõi AOT + cửa sổ cài đặt + DLL native của WPF). Không exe nào ghi ra exe
;     khác lúc chạy - đó là lý do đổi khỏi bản một file (lõi nhúng rồi giải nén Settings, dáng dropper).
;   - Bộ cài KHÔNG ghi tự khởi động: công tắc trong cửa sổ cài đặt là nguồn sự thật duy nhất.

#define AppName        "WWKeyMouse"
#define AppPublisher   "WWApp"
#define AppExeName     "WWKeyMouse.exe"
#define SettingsExe    "WWKeyMouse.Settings.exe"
#define SourceDir      "..\artifacts\WWKeyMouse"
; publish.ps1 truyền /DAppVersion=x.y.z để tên bộ cài khớp tên zip.
#ifndef AppVersion
  #define AppVersion GetVersionNumbersString(SourceDir + "\" + AppExeName)
#endif

[Setup]
AppId={{CE0B648B-E690-4C86-87ED-CC6236405D3C}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
; Dữ liệu (keymap.json, cấu hình đã lưu) ở %APPDATA%\WWKeyMouse - tách khỏi thư mục chương trình.
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\artifacts
OutputBaseFilename={#AppName}-{#AppVersion}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
UninstallDisplayIcon={app}\{#AppExeName}
MinVersion=10.0.19041

[Languages]
Name: "vi"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Tạo biểu tượng trên màn hình nền"; GroupDescription: "Biểu tượng:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\{#AppName}";               Filename: "{app}\{#AppExeName}"
Name: "{group}\{#AppName} - cài đặt";     Filename: "{app}\{#SettingsExe}"
Name: "{group}\Gỡ cài đặt {#AppName}";    Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}";         Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
; Lõi đang chạy quyền admin (tác vụ lúc đăng nhập) bị dừng lúc cài thì bật lại đúng kiểu đó, kể cả cài im lặng.
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN {#AppName}"; Flags: runhidden; Check: RestartTask
; Lõi quyền thường đang chạy (vd cập nhật im lặng từ nút "Cập nhật ngay") thì bật lại luôn, không hỏi: người dùng
; điều khiển chuột bằng chính app này.
Filename: "{app}\{#AppExeName}"; Flags: nowait; Check: RestartCore
Filename: "{app}\{#AppExeName}"; Description: "Chạy {#AppName} ngay"; Flags: nowait postinstall skipifsilent; Check: not RestartTask and not RestartCore

; Gỡ cài đặt KHÔNG xoá tác vụ "WWKeyMouse": tên tác vụ dùng chung cho mọi bản, nó có thể trỏ tới bản ở chỗ khác
; (bản dev, bản portable) đang là công cụ chuột duy nhất của người dùng. Tác vụ trỏ tới exe đã gỡ chỉ chạy hụt lúc
; đăng nhập; muốn bỏ hẳn thì tắt "Chạy quyền admin" trong cửa sổ cài đặt trước khi gỡ.
; Không [UninstallDelete]: dữ liệu ở %APPDATA%\WWKeyMouse cố ý giữ lại (gỡ để nâng cấp là chuyện thường).

[Code]
const
  WM_CLOSE = $0010;
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ApprovedKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';

var
  TaskStopped, CoreStopped: Boolean;

function RestartTask(): Boolean;
begin
  Result := TaskStopped;
end;

function RestartCore(): Boolean;
begin
  Result := CoreStopped and not TaskStopped;
end;

{ Đóng lõi êm (WM_CLOSE) để nó trả lại con trỏ chuột và thả phím/nút đang giữ; giết ngang thì con trỏ có thể
  còn trong suốt tới lần lõi chạy lại. }
procedure StopCore();
var
  I, Code: Integer;
  W: HWND;
begin
  for I := 1 to 10 do
  begin
    W := FindWindowByClassName('WWKeyMouseCore');
    if W = 0 then Exit;
    CoreStopped := True;
    PostMessage(W, WM_CLOSE, 0, 0);
    Sleep(300);
  end;
  { Còn cửa sổ = lõi quyền admin: UIPI chặn WM_CLOSE từ bộ cài quyền thường, nhưng tác vụ của chính người dùng thì dừng được. }
  if Exec(ExpandConstant('{sys}\schtasks.exe'), '/End /TN {#AppName}', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
    TaskStopped := True;
  Sleep(1000);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopCore();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopCore();
  Result := True;
end;

{ Gỡ khoá Run do cửa sổ cài đặt ghi - chỉ khi nó trỏ vào bản đang gỡ. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Cmd: String;
  Code: Integer;
begin
  { Lõi bị dừng qua tác vụ (có thể là bản ở chỗ khác) thì bật lại - đừng để người dùng mất chuột vì gỡ bản này. }
  if (CurUninstallStep = usPostUninstall) and TaskStopped then
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Run /TN {#AppName}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if CurUninstallStep <> usUninstall then Exit;
  if RegQueryStringValue(HKCU, RunKey, '{#AppName}', Cmd) and (Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Cmd)) > 0) then
  begin
    RegDeleteValue(HKCU, RunKey, '{#AppName}');
    RegDeleteValue(HKCU, ApprovedKey, '{#AppName}');
  end;
end;
