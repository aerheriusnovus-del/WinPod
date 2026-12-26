#ifndef AppVersion
  #define AppVersion "0.5.0"
#endif
#define DashPos Pos("-", AppVersion)
#define CleanNumeric AppVersion
#if DashPos > 0
  #define CleanNumeric Copy(CleanNumeric, 1, DashPos - 1)
#endif
#define PlusPos Pos("+", CleanNumeric)
#if PlusPos > 0
  #define CleanNumeric Copy(CleanNumeric, 1, PlusPos - 1)
#endif
#ifndef NumericVersion
  #define NumericVersion CleanNumeric
#endif
#ifndef StagingDir
  #define StagingDir "..\dist"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist-installer"
#endif
#ifndef LangFile
  #define LangFile "ChineseSimplified.isl"
#endif

[Setup]
AppId={{7D3F9E4A-2C81-4B6E-9A15-5E8C3F2D7B10}
AppName=AirToss
AppVersion={#AppVersion}
AppVerName=AirToss {#AppVersion}
VersionInfoVersion={#NumericVersion}.0
AppPublisher=AirToss
AppPublisherURL=https://github.com/aerheriusnovus-del/AirToss
AppSupportURL=https://github.com/aerheriusnovus-del/AirToss/releases
DefaultDirName={localappdata}\Programs\AirToss
DefaultGroupName=AirToss
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\Assets\AirTossSetup.ico
UninstallDisplayIcon={app}\AirToss.exe
UninstallDisplayName=AirToss
OutputDir={#OutputDir}
OutputBaseFilename=AirToss-Setup-{#AppVersion}-x64
CloseApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "{#LangFile}"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："

[Files]
Source: "{#StagingDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\AirToss"; Filename: "{app}\AirToss.exe"
Name: "{group}\卸载 AirToss"; Filename: "{uninstallexe}"
Name: "{autodesktop}\AirToss"; Filename: "{app}\AirToss.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\AirToss.exe"; Description: "立即启动 AirToss"; Flags: nowait postinstall skipifsilent

[Code]
const
  AirTossAppKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7D3F9E4A-2C81-4B6E-9A15-5E8C3F2D7B10}_is1';
  LegacyWinPodAppKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B4E7A2D6-8F1C-4A3E-9C5B-6D2F8E1A7C40}_is1';
  AirTossLatestUrl = 'https://github.com/aerheriusnovus-del/AirToss/releases/latest';
  VbCablePageUrl = 'https://vb-audio.com/Cable/';
  VbCableZipUrl = 'https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip';

var
  CheckUpdateBtn: TNewButton;
  UpdateHintLabel: TNewStaticText;
  VbCablePage: TWizardPage;
  PendingUninstallExe: string;
  PendingUninstallDir: string;
  PendingLegacyUninstallExe: string;
  PendingLegacyDir: string;

function StripQuotes(const Value: string): string;
begin
  Result := Trim(Value);
  if (Length(Result) >= 2) and (Result[1] = '"') and (Result[Length(Result)] = '"') then
    Result := Copy(Result, 2, Length(Result) - 2);
end;

function StripVersionSuffix(const Value: string): string;
var
  I: Integer;
  S: string;
begin
  Result := '';
  S := Trim(Value);
  if (Length(S) > 0) and ((S[1] = 'v') or (S[1] = 'V')) then
    Delete(S, 1, 1);
  I := 1;
  while (I <= Length(S)) and (((S[I] >= '0') and (S[I] <= '9')) or (S[I] = '.')) do
  begin
    Result := Result + S[I];
    I := I + 1;
  end;
  while (Length(Result) > 0) and (Result[Length(Result)] = '.') do
    Delete(Result, Length(Result), 1);
end;

function ExtractTagVersion(const Text: string): string;
var
  P: Integer;
  S: string;
begin
  Result := '';
  S := Text;
  P := Pos('/tag/', S);
  if P <= 0 then Exit;
  Delete(S, 1, P + 4);
  Result := StripVersionSuffix(S);
end;

function IsAllowedReleaseUrl(const Url: string): Boolean;
begin
  Result := Pos('https://github.com/aerheriusnovus-del/airtoss/releases/', Lowercase(Trim(Url))) = 1;
end;

function FindExistingInstallByKey(const AppKey: string; var InstalledVer, InstalledDir, UninstExe: string): Boolean;
begin
  Result := False;
  InstalledVer := '';
  InstalledDir := '';
  UninstExe := '';

  if RegKeyExists(HKEY_CURRENT_USER, AppKey) then
  begin
    RegQueryStringValue(HKEY_CURRENT_USER, AppKey, 'DisplayVersion', InstalledVer);
    RegQueryStringValue(HKEY_CURRENT_USER, AppKey, 'InstallLocation', InstalledDir);
    RegQueryStringValue(HKEY_CURRENT_USER, AppKey, 'UninstallString', UninstExe);
    UninstExe := StripQuotes(UninstExe);
    if (InstalledDir = '') and (UninstExe <> '') then
      InstalledDir := ExtractFileDir(UninstExe);
    Result := FileExists(UninstExe);
    if Result then Exit;
  end;

  if RegKeyExists(HKEY_LOCAL_MACHINE, AppKey) then
  begin
    RegQueryStringValue(HKEY_LOCAL_MACHINE, AppKey, 'DisplayVersion', InstalledVer);
    RegQueryStringValue(HKEY_LOCAL_MACHINE, AppKey, 'InstallLocation', InstalledDir);
    RegQueryStringValue(HKEY_LOCAL_MACHINE, AppKey, 'UninstallString', UninstExe);
    UninstExe := StripQuotes(UninstExe);
    if (InstalledDir = '') and (UninstExe <> '') then
      InstalledDir := ExtractFileDir(UninstExe);
    Result := FileExists(UninstExe);
  end;
end;

function FindExistingInstall(var InstalledVer, InstalledDir, UninstExe: string): Boolean;
begin
  Result := FindExistingInstallByKey(AirTossAppKey, InstalledVer, InstalledDir, UninstExe);
end;

function FindLegacyWinPodInstall(var LegacyVer, LegacyDir, LegacyUninstExe: string): Boolean;
var
  FallbackDir, FallbackUninst: string;
begin
  Result := FindExistingInstallByKey(LegacyWinPodAppKey, LegacyVer, LegacyDir, LegacyUninstExe);
  if Result then Exit;

  FallbackDir := ExpandConstant('{localappdata}\Programs\WinPod');
  FallbackUninst := AddBackslash(FallbackDir) + 'unins000.exe';
  if FileExists(FallbackUninst) then
  begin
    LegacyVer := '';
    LegacyDir := FallbackDir;
    LegacyUninstExe := FallbackUninst;
    Result := True;
  end
  else if FileExists(AddBackslash(FallbackDir) + 'WinPod.exe') then
  begin
    LegacyVer := '';
    LegacyDir := FallbackDir;
    LegacyUninstExe := '';
    Result := True;
  end;
end;

procedure StopRunningAirToss(const TargetDir: string);
var
  ResultCode: Integer;
  ScriptPath, ScriptBody, CleanDir, Param: string;
begin
  CleanDir := RemoveBackslashUnlessRoot(Trim(TargetDir));
  ScriptPath := ExpandConstant('{tmp}\airtoss-stop.ps1');
  ScriptBody :=
    'param([string]$TargetDir)' + #13#10 +
    '$ErrorActionPreference = ''SilentlyContinue''' + #13#10 +
    '$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value' + #13#10 +
    '$sess = (Get-Process -Id $PID).SessionId' + #13#10 +
    '$pipeNames = @("AirToss.v1.$sid.$sess", "WinPod.v1.$sid.$sess")' + #13#10 +
    '$names = @(''AirToss'', ''AirToss.Window'', ''airtoss-engine'', ''WinPod'', ''WinPod.Window'', ''winpod-engine'')' + #13#10 +
    '$normDir = ''''' + #13#10 +
    'if ($TargetDir) { $normDir = $TargetDir.Trim().TrimEnd(''\'') + ''\'' }' + #13#10 +
    'function Get-TargetProcs {' + #13#10 +
    '  $cim = @{}' + #13#10 +
    '  try {' + #13#10 +
    '    foreach ($w in (Get-CimInstance Win32_Process -Filter "SessionId = $sess AND (Name = ''AirToss.exe'' OR Name = ''AirToss.Window.exe'' OR Name = ''airtoss-engine.exe'' OR Name = ''WinPod.exe'' OR Name = ''WinPod.Window.exe'' OR Name = ''winpod-engine.exe'')")) {' + #13#10 +
    '      if ($w.ExecutablePath) { $cim[[int]$w.ProcessId] = $w.ExecutablePath }' + #13#10 +
    '    }' + #13#10 +
    '  } catch {}' + #13#10 +
    '  $result = @()' + #13#10 +
    '  foreach ($p in (Get-Process -Name $names)) {' + #13#10 +
    '    if ($p.SessionId -ne $sess) { continue }' + #13#10 +
    '    $path = $cim[[int]$p.Id]' + #13#10 +
    '    if (-not $path) { try { $path = $p.MainModule.FileName } catch {} }' + #13#10 +
    '    if ($normDir) {' + #13#10 +
    '      if ($path) {' + #13#10 +
    '        if ($path.StartsWith($normDir, [StringComparison]::OrdinalIgnoreCase)) { $result += $p }' + #13#10 +
    '      } else {' + #13#10 +
    '        $result += $p' + #13#10 +
    '      }' + #13#10 +
    '    } else {' + #13#10 +
    '      $result += $p' + #13#10 +
    '    }' + #13#10 +
    '  }' + #13#10 +
    '  return $result' + #13#10 +
    '}' + #13#10 +
    '$procs = @(Get-TargetProcs)' + #13#10 +
    'if ($procs.Count -eq 0) { exit 0 }' + #13#10 +
    'foreach ($pn in $pipeNames) {' + #13#10 +
    '  try {' + #13#10 +
    '    $pipe = [IO.Pipes.NamedPipeClientStream]::new(''.'', $pn, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)' + #13#10 +
    '    $pipe.Connect(1200)' + #13#10 +
    '    $w = [IO.StreamWriter]::new($pipe, [Text.UTF8Encoding]::new($false), 1024, $true)' + #13#10 +
    '    $r = [IO.StreamReader]::new($pipe, [Text.UTF8Encoding]::new($false), $false, 1024, $true)' + #13#10 +
    '    $w.WriteLine(''{"Action":"exit"}''); $w.Flush()' + #13#10 +
    '    $t = $r.ReadLineAsync(); $null = $t.Wait(2000)' + #13#10 +
    '    $r.Dispose(); $w.Dispose(); $pipe.Dispose()' + #13#10 +
    '  } catch {}' + #13#10 +
    '}' + #13#10 +
    '$deadline = [DateTime]::UtcNow.AddMilliseconds(6000)' + #13#10 +
    'while ([DateTime]::UtcNow -lt $deadline) {' + #13#10 +
    '  $procs = @(Get-TargetProcs)' + #13#10 +
    '  if ($procs.Count -eq 0) { exit 0 }' + #13#10 +
    '  Start-Sleep -Milliseconds 200' + #13#10 +
    '}' + #13#10 +
    '$procs = @(Get-TargetProcs)' + #13#10 +
    'foreach ($p in $procs) { try { Stop-Process -Id $p.Id -Force } catch {} }' + #13#10 +
    '$killDeadline = [DateTime]::UtcNow.AddMilliseconds(3000)' + #13#10 +
    'while ([DateTime]::UtcNow -lt $killDeadline) {' + #13#10 +
    '  $procs = @(Get-TargetProcs)' + #13#10 +
    '  if ($procs.Count -eq 0) { break }' + #13#10 +
    '  Start-Sleep -Milliseconds 150' + #13#10 +
    '}' + #13#10;

  if SaveStringToFile(ScriptPath, ScriptBody, False) then
  begin
    Param := '-NoProfile -ExecutionPolicy Bypass -File "' + ScriptPath + '" -TargetDir "' + CleanDir + '"';
    Exec('powershell.exe', Param, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    DeleteFile(ScriptPath);
  end;
end;

function InitializeSetup(): Boolean;
var
  InstalledVer, InstalledDir, UninstExe, DisplayVer, DisplayDir, CleanInst, CleanApp, Msg: string;
  LegacyVer, LegacyDir, LegacyUninstExe, LegacyDisplayVer, LegacyDisplayDir: string;
  InstPacked, AppPacked: Int64;
  Choice, Cmp: Integer;
begin
  Result := True;
  PendingUninstallExe := '';
  PendingUninstallDir := '';
  PendingLegacyUninstallExe := '';
  PendingLegacyDir := '';
  if WizardSilent() then Exit;

  if FindExistingInstall(InstalledVer, InstalledDir, UninstExe) then
  begin
    DisplayVer := InstalledVer;
    if DisplayVer = '' then DisplayVer := '未知版本';
    DisplayDir := InstalledDir;
    if DisplayDir = '' then DisplayDir := '（默认目录）';
    CleanInst := StripVersionSuffix(InstalledVer);
    CleanApp := StripVersionSuffix('{#AppVersion}');

    if (CleanInst <> '') and (CleanApp <> '') and StrToVersion(CleanInst, InstPacked) and StrToVersion(CleanApp, AppPacked) then
    begin
      Cmp := ComparePackedVersion(InstPacked, AppPacked);
      if Cmp > 0 then
      begin
        Msg := '检测到本机已安装更新版本 AirToss v' + DisplayVer + '（当前安装包为 v{#AppVersion}）。' + #13#10 +
               '安装目录：' + DisplayDir + #13#10#13#10 +
               '为避免错误降级，请选择操作：' + #13#10 +
               '• 点击“是”：卸载较高版本并安装 v{#AppVersion}（保留个人配置与音箱记录）' + #13#10 +
               '• 点击“否”：取消安装并退出';
        Choice := MsgBox(Msg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2);
        if Choice = IDYES then
        begin
          PendingUninstallExe := UninstExe;
          PendingUninstallDir := InstalledDir;
        end
        else
          Result := False;
      end
      else if Cmp = 0 then
      begin
        Msg := '检测到本机已安装 AirToss v' + DisplayVer + '。' + #13#10 +
               '安装目录：' + DisplayDir + #13#10#13#10 +
               '为避免重复安装或重复下载，请先选择操作：' + #13#10 +
               '• 点击“是”：卸载现有版本并重新安装（保留个人配置与音箱记录）' + #13#10 +
               '• 点击“否”：取消安装并退出';
        Choice := MsgBox(Msg, mbConfirmation, MB_YESNO);
        if Choice = IDYES then
        begin
          PendingUninstallExe := UninstExe;
          PendingUninstallDir := InstalledDir;
        end
        else
          Result := False;
      end
      else
      begin
        Msg := '检测到本机已安装旧版 AirToss v' + DisplayVer + '（当前安装包为 v{#AppVersion}）。' + #13#10 +
               '安装目录：' + DisplayDir + #13#10#13#10 +
               '• 点击“是”：先卸载旧版再重新安装（保留个人配置）' + #13#10 +
               '• 点击“否”：直接覆盖升级' + #13#10 +
               '• 点击“取消”：退出安装';
        Choice := MsgBox(Msg, mbConfirmation, MB_YESNOCANCEL);
        if Choice = IDYES then
        begin
          PendingUninstallExe := UninstExe;
          PendingUninstallDir := InstalledDir;
        end
        else if Choice = IDCANCEL then
          Result := False;
      end;
    end
    else
    begin
      Msg := '检测到本机已安装 AirToss（版本信息：' + DisplayVer + '）。' + #13#10 +
             '安装目录：' + DisplayDir + #13#10#13#10 +
             '• 点击“是”：先卸载现有版本再重新安装（保留个人配置）' + #13#10 +
             '• 点击“否”：直接覆盖安装' + #13#10 +
             '• 点击“取消”：退出安装';
      Choice := MsgBox(Msg, mbConfirmation, MB_YESNOCANCEL);
      if Choice = IDYES then
      begin
        PendingUninstallExe := UninstExe;
        PendingUninstallDir := InstalledDir;
      end
      else if Choice = IDCANCEL then
        Result := False;
    end;
  end;

  if Result and FindLegacyWinPodInstall(LegacyVer, LegacyDir, LegacyUninstExe) then
  begin
    LegacyDisplayVer := LegacyVer;
    if LegacyDisplayVer = '' then LegacyDisplayVer := '未知版本';
    LegacyDisplayDir := LegacyDir;
    if LegacyDisplayDir = '' then LegacyDisplayDir := '（默认目录）';

    Msg := '检测到本机安装有旧名称版本 WinPod（' + LegacyDisplayVer + '）。' + #13#10 +
           '本项目现已正式更名为 AirToss，WinPod 为历史旧名称。' + #13#10 +
           '旧版目录：' + LegacyDisplayDir + #13#10#13#10 +
           '• 点击“是”：在安装 AirToss v{#AppVersion} 前自动卸载旧名称 WinPod（完整保留个人配置、均衡器规则与 HomePod 配对记录，首次启动 AirToss 时自动迁移）' + #13#10 +
           '• 点击“否”：取消安装并退出';
    Choice := MsgBox(Msg, mbConfirmation, MB_YESNO);
    if Choice = IDYES then
    begin
      PendingLegacyUninstallExe := LegacyUninstExe;
      PendingLegacyDir := LegacyDir;
    end
    else
      Result := False;
  end;
end;

procedure CheckUpdateButtonClick(Sender: TObject);
var
  Req: Variant;
  Location, RemoteVer: string;
  RemotePacked, LocalPacked: Int64;
  Code: Integer;
begin
  CheckUpdateBtn.Enabled := False;
  UpdateHintLabel.Caption := '正在连接 GitHub 检查最新版本...';
  try
    try
      Req := CreateOleObject('WinHttp.WinHttpRequest.5.1');
      Req.Open('HEAD', AirTossLatestUrl, False);
      Req.SetTimeouts(4000, 4000, 4000, 4000);
      Req.Option(6) := False;
      Req.Send('');

      Location := '';
      if (Req.Status >= 300) and (Req.Status < 400) then
      begin
        Location := Req.GetResponseHeader('Location');
        Location := Trim(Location);
        if (Length(Location) > 0) and (Location[1] = '/') then
          Location := 'https://github.com' + Location;
        if not IsAllowedReleaseUrl(Location) then
          Location := '';
      end;

      RemoteVer := ExtractTagVersion(Location);
      if (RemoteVer <> '') and StrToVersion(RemoteVer, RemotePacked) and StrToVersion(StripVersionSuffix('{#AppVersion}'), LocalPacked) then
      begin
        if ComparePackedVersion(RemotePacked, LocalPacked) > 0 then
        begin
          UpdateHintLabel.Caption := '发现线上新版本 v' + RemoteVer + '（当前安装包 v{#AppVersion}）。';
          if MsgBox('发现线上新版本 v' + RemoteVer + '（当前安装包为 v{#AppVersion}）。' + #13#10 +
                    '是否打开 GitHub 发布页下载最新版？' + #13#10#13#10 +
                    '提示：中国大陆若无法直连 GitHub，请先开启代理后下载。', mbConfirmation, MB_YESNO) = IDYES then
          begin
            if not IsAllowedReleaseUrl(Location) then
              Location := AirTossLatestUrl;
            ShellExec('open', Location, '', '', SW_SHOW, ewNoWait, Code);
          end;
        end
        else
        begin
          UpdateHintLabel.Caption := '当前安装包 v{#AppVersion} 已是最新版本，无需重复下载。';
        end;
      end
      else
      begin
        UpdateHintLabel.Caption := '未识别到有效版本号，可直接继续安装，或点开源页面核对。';
      end;
    except
      UpdateHintLabel.Caption := '暂无法连接 GitHub（国内网络请检查代理），不影响直接继续安装当前版本。';
    end;
  finally
    CheckUpdateBtn.Enabled := True;
  end;
end;

function IsVbCableInstalled(): Boolean;
begin
  Result :=
    RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:VBCABLE {87459874-1236-4469-8123-123456789012}') or
    RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:VBCABLE {87459874-1236-4469-8123-123456789012}') or
    FileExists(ExpandConstant('{commonpf64}\VB\CABLE\VBCABLE_Setup_x64.exe')) or
    FileExists(ExpandConstant('{sys}\drivers\vbaudio_cable64_win7.sys'));
end;

procedure DownloadVbCableZipClick(Sender: TObject);
var
  Code: Integer;
begin
  ShellExec('open', VbCableZipUrl, '', '', SW_SHOW, ewNoWait, Code);
end;

procedure OpenVbCablePageClick(Sender: TObject);
var
  Code: Integer;
begin
  ShellExec('open', VbCablePageUrl, '', '', SW_SHOW, ewNoWait, Code);
end;

procedure InitializeWizard();
var
  StatusLbl, GuideLbl: TNewStaticText;
  DirectBtn, PageBtn: TNewButton;
begin
  CheckUpdateBtn := TNewButton.Create(WizardForm);
  CheckUpdateBtn.Parent := WizardForm.WelcomePage;
  CheckUpdateBtn.Left := WizardForm.WelcomeLabel2.Left;
  CheckUpdateBtn.Top := WizardForm.WelcomeLabel2.Top + WizardForm.WelcomeLabel2.Height + ScaleY(12);
  CheckUpdateBtn.Width := ScaleX(148);
  CheckUpdateBtn.Height := ScaleY(26);
  CheckUpdateBtn.Caption := '检查在线最新版本';
  CheckUpdateBtn.OnClick := @CheckUpdateButtonClick;

  UpdateHintLabel := TNewStaticText.Create(WizardForm);
  UpdateHintLabel.Parent := WizardForm.WelcomePage;
  UpdateHintLabel.Left := CheckUpdateBtn.Left;
  UpdateHintLabel.Top := CheckUpdateBtn.Top + CheckUpdateBtn.Height + ScaleY(8);
  UpdateHintLabel.Width := WizardForm.WelcomeLabel2.Width;
  UpdateHintLabel.WordWrap := True;
  UpdateHintLabel.Caption := '当前版本：v{#AppVersion}（原 WinPod 已更名为 AirToss）。若遇 SmartScreen 提示，点“更多信息 → 仍要运行”即可。';

  VbCablePage := CreateCustomPage(wpSelectTasks,
    '可选组件：VB-CABLE 虚拟声卡',
    '用于开启逐程序均衡器（EQ）与更干净的后台音频隔离');

  StatusLbl := TNewStaticText.Create(VbCablePage);
  StatusLbl.Parent := VbCablePage.Surface;
  StatusLbl.Left := 0;
  StatusLbl.Top := 0;
  StatusLbl.Width := VbCablePage.SurfaceWidth;
  StatusLbl.WordWrap := True;
  if IsVbCableInstalled() then
    StatusLbl.Caption := '本机状态：已检测到 VB-CABLE 虚拟声卡，安装完成后可直接使用完整功能。'
  else
    StatusLbl.Caption := '本机状态：未检测到 VB-CABLE。不安装也可直接点击“下一步”装好 AirToss，使用免虚拟声卡直连听歌/看视频。';

  DirectBtn := TNewButton.Create(VbCablePage);
  DirectBtn.Parent := VbCablePage.Surface;
  DirectBtn.Left := 0;
  DirectBtn.Top := StatusLbl.Top + StatusLbl.Height + ScaleY(12);
  DirectBtn.Width := ScaleX(230);
  DirectBtn.Height := ScaleY(28);
  DirectBtn.Caption := '直链下载 VB-CABLE（约 1.3 MB）';
  DirectBtn.OnClick := @DownloadVbCableZipClick;

  PageBtn := TNewButton.Create(VbCablePage);
  PageBtn.Parent := VbCablePage.Surface;
  PageBtn.Left := DirectBtn.Left + DirectBtn.Width + ScaleX(10);
  PageBtn.Top := DirectBtn.Top;
  PageBtn.Width := ScaleX(160);
  PageBtn.Height := ScaleY(28);
  PageBtn.Caption := '打开 VB-Audio 官网';
  PageBtn.OnClick := @OpenVbCablePageClick;

  GuideLbl := TNewStaticText.Create(VbCablePage);
  GuideLbl.Parent := VbCablePage.Surface;
  GuideLbl.Left := 0;
  GuideLbl.Top := DirectBtn.Top + DirectBtn.Height + ScaleY(14);
  GuideLbl.Width := VbCablePage.SurfaceWidth;
  GuideLbl.WordWrap := True;
  GuideLbl.Caption :=
    '如需开启“逐程序均衡器”，请点击上方按钮自行下载（官方源中国大陆通常可直接下载）：' + #13#10 +
    '1. 先将下载的 VBCABLE_Driver_Pack46.zip 完整解压到文件夹（不要在压缩包里直接点开）；' + #13#10 +
    '2. 右键解压后的 VBCABLE_Setup_x64.exe →“以管理员身份运行”→ 点击 Install Driver；' + #13#10 +
    '3. 安装完成后重启一次电脑，再在 AirToss“设置 → 音频”中选用即可。' + #13#10#13#10 +
    '注：因 VB-Audio 许可协议限制，第三方安装包不可直接内置分发其驱动文件。';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  AppDir, LegacyPrefix, RunVal: string;
begin
  Result := '';
  AppDir := ExpandConstant('{app}');
  StopRunningAirToss(AppDir);
  if (PendingUninstallDir <> '') and (CompareText(RemoveBackslashUnlessRoot(PendingUninstallDir), RemoveBackslashUnlessRoot(AppDir)) <> 0) then
    StopRunningAirToss(PendingUninstallDir);
  if PendingLegacyDir <> '' then
    StopRunningAirToss(PendingLegacyDir);

  if (PendingUninstallExe <> '') and FileExists(PendingUninstallExe) then
  begin
    if not Exec(PendingUninstallExe, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /KEEPDATA', '', SW_SHOW, ewWaitUntilTerminated, Code) or (Code <> 0) then
    begin
      Result := '现有 AirToss 版本卸载未完成（退出码 ' + IntToStr(Code) + '），请先在系统设置中手动卸载后再试。';
      Exit;
    end;
    StopRunningAirToss(AppDir);
  end;

  if (PendingLegacyUninstallExe <> '') and FileExists(PendingLegacyUninstallExe) then
  begin
    if not Exec(PendingLegacyUninstallExe, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /KEEPDATA', '', SW_SHOW, ewWaitUntilTerminated, Code) or (Code <> 0) then
    begin
      Result := '旧名称版本 WinPod 卸载未完成（退出码 ' + IntToStr(Code) + '），请先在系统设置中手动卸载 WinPod 后再试。';
      Exit;
    end;
    StopRunningAirToss(PendingLegacyDir);
  end;

  if PendingLegacyDir <> '' then
  begin
    LegacyPrefix := Lowercase(AddBackslash(PendingLegacyDir));
    if RegQueryStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'WinPod', RunVal) then
    begin
      if Pos(LegacyPrefix, Lowercase(RunVal)) > 0 then
        RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'WinPod');
    end;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunVal, AppPrefix, DataDir: string;
  KeepData: Boolean;
  I: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopRunningAirToss(ExpandConstant('{app}'));
    Exit;
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    AppPrefix := Lowercase(AddBackslash(ExpandConstant('{app}')));
    if RegQueryStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AirToss', RunVal) then
    begin
      if Pos(AppPrefix, Lowercase(RunVal)) > 0 then
        RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AirToss');
    end;

    KeepData := False;
    for I := 1 to ParamCount do
    begin
      if CompareText(ParamStr(I), '/KEEPDATA') = 0 then
        KeepData := True;
    end;

    if (not UninstallSilent()) and (not KeepData) then
    begin
      DataDir := ExpandConstant('{localappdata}\AirToss');
      if DirExists(DataDir) then
      begin
        if MsgBox('是否同时清理个人配置、均衡器规则与音箱配对记录？' + #13#10 + '目录：' + DataDir,
                  mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        begin
          if not DelTree(DataDir, True, True, True) then
            MsgBox('部分配置文件因被占用未能清理，可稍后手动删除目录：' + #13#10 + DataDir, mbInformation, MB_OK);
        end;
      end;
    end;
  end;
end;
