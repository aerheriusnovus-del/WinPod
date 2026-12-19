#ifndef AppVersion
  #define AppVersion "0.2.1"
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
AppId={{B4E7A2D6-8F1C-4A3E-9C5B-6D2F8E1A7C40}
AppName=WinPod
AppVersion={#AppVersion}
AppVerName=WinPod {#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppPublisher=WinPod
AppPublisherURL=https://github.com/aerheriusnovus-del/WinPod
AppSupportURL=https://github.com/aerheriusnovus-del/WinPod/releases
DefaultDirName={localappdata}\Programs\WinPod
DefaultGroupName=WinPod
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\Assets\WinPodSetup.ico
UninstallDisplayIcon={app}\WinPod.exe
UninstallDisplayName=WinPod
OutputDir={#OutputDir}
OutputBaseFilename=WinPod-Setup-{#AppVersion}-x64
CloseApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "{#LangFile}"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："

[Files]
Source: "{#StagingDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\WinPod"; Filename: "{app}\WinPod.exe"
Name: "{group}\卸载 WinPod"; Filename: "{uninstallexe}"
Name: "{autodesktop}\WinPod"; Filename: "{app}\WinPod.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\WinPod.exe"; Description: "立即启动 WinPod"; Flags: nowait postinstall skipifsilent

[Code]
const
  WinPodAppKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B4E7A2D6-8F1C-4A3E-9C5B-6D2F8E1A7C40}_is1';
  WinPodLatestUrl = 'https://github.com/aerheriusnovus-del/WinPod/releases/latest';
  VbCablePageUrl = 'https://vb-audio.com/Cable/';
  VbCableZipUrl = 'https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip';

var
  CheckUpdateBtn: TNewButton;
  UpdateHintLabel: TNewStaticText;
  VbCablePage: TWizardPage;

function StripQuotes(const Value: string): string;
begin
  Result := Trim(Value);
  if (Length(Result) >= 2) and (Result[1] = '"') and (Result[Length(Result)] = '"') then
    Result := Copy(Result, 2, Length(Result) - 2);
end;

function ExtractTagVersion(const Text: string): string;
var
  P, I: Integer;
  S: string;
begin
  Result := '';
  S := Text;
  P := Pos('/tag/', S);
  if P > 0 then
    Delete(S, 1, P + 4);
  if (Length(S) > 0) and ((S[1] = 'v') or (S[1] = 'V')) then
    Delete(S, 1, 1);
  I := 1;
  while (I <= Length(S)) and (((S[I] >= '0') and (S[I] <= '9')) or (S[I] = '.')) do
  begin
    Result := Result + S[I];
    I := I + 1;
  end;
end;

function FindExistingInstall(var InstalledVer, InstalledDir, UninstExe: string): Boolean;
begin
  Result := False;
  InstalledVer := '';
  InstalledDir := '';
  UninstExe := '';

  if RegKeyExists(HKEY_CURRENT_USER, WinPodAppKey) then
  begin
    RegQueryStringValue(HKEY_CURRENT_USER, WinPodAppKey, 'DisplayVersion', InstalledVer);
    RegQueryStringValue(HKEY_CURRENT_USER, WinPodAppKey, 'InstallLocation', InstalledDir);
    RegQueryStringValue(HKEY_CURRENT_USER, WinPodAppKey, 'UninstallString', UninstExe);
    UninstExe := StripQuotes(UninstExe);
    Result := FileExists(UninstExe);
    if Result then Exit;
  end;

  if RegKeyExists(HKEY_LOCAL_MACHINE, WinPodAppKey) then
  begin
    RegQueryStringValue(HKEY_LOCAL_MACHINE, WinPodAppKey, 'DisplayVersion', InstalledVer);
    RegQueryStringValue(HKEY_LOCAL_MACHINE, WinPodAppKey, 'InstallLocation', InstalledDir);
    RegQueryStringValue(HKEY_LOCAL_MACHINE, WinPodAppKey, 'UninstallString', UninstExe);
    UninstExe := StripQuotes(UninstExe);
    Result := FileExists(UninstExe);
  end;
end;

procedure StopRunningWinPod();
var
  ResultCode: Integer;
  Cmd: string;
begin
  Cmd := '-NoProfile -ExecutionPolicy Bypass -Command "' +
    '$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value;' +
    '$sess=(Get-Process -Id $PID).SessionId;' +
    '$pn=\"WinPod.v1.$sid.$sess\";' +
    'if(Get-Process -Name WinPod,WinPod.Window,winpod-engine -ErrorAction SilentlyContinue){' +
    '  try{$p=[IO.Pipes.NamedPipeClientStream]::new(''.'',$pn,[IO.Pipes.PipeDirection]::InOut);' +
    '  $p.Connect(1200);$w=[IO.StreamWriter]::new($p,[Text.UTF8Encoding]::new($false),1024,$true);' +
    '  $w.WriteLine(''{\"Action\":\"exit\"}'');$w.Flush();$p.Dispose()}catch{};' +
    '  Start-Sleep -Milliseconds 1200;' +
    '  Stop-Process -Name WinPod.Window,WinPod,winpod-engine -Force -ErrorAction SilentlyContinue' +
    '}"';
  Exec('powershell.exe', Cmd, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function InitializeSetup(): Boolean;
var
  InstalledVer, InstalledDir, UninstExe, Msg: string;
  InstPacked, AppPacked: Int64;
  Choice, Code: Integer;
begin
  Result := True;
  if WizardSilent() then Exit;

  if FindExistingInstall(InstalledVer, InstalledDir, UninstExe) then
  begin
    if InstalledVer = '' then InstalledVer := '未知版本';
    if InstalledDir = '' then InstalledDir := '（默认目录）';

    if StrToVersion(InstalledVer, InstPacked) and StrToVersion('{#AppVersion}', AppPacked) and (ComparePackedVersion(InstPacked, AppPacked) >= 0) then
    begin
      Msg := '检测到本机已安装 WinPod v' + InstalledVer + '。' + #13#10 +
             '安装目录：' + InstalledDir + #13#10#13#10 +
             '为避免重复安装或重复下载，请先选择操作：' + #13#10 +
             '• 点击“是”：卸载现有版本并重新安装（保留个人配置与音箱记录）' + #13#10 +
             '• 点击“否”：取消安装并退出';
      Choice := MsgBox(Msg, mbConfirmation, MB_YESNO);
      if Choice = IDYES then
      begin
        StopRunningWinPod();
        if not Exec(UninstExe, '/VERYSILENT /NORESTART /KEEPDATA', '', SW_SHOW, ewWaitUntilTerminated, Code) or (Code <> 0) then
        begin
          MsgBox('现有版本卸载未完成（退出码 ' + IntToStr(Code) + '），请先在系统设置中手动卸载后再试。', mbError, MB_OK);
          Result := False;
        end;
      end
      else
      begin
        Result := False;
      end;
    end
    else
    begin
      Msg := '检测到本机已安装旧版 WinPod v' + InstalledVer + '（当前安装包为 v{#AppVersion}）。' + #13#10 +
             '安装目录：' + InstalledDir + #13#10#13#10 +
             '• 点击“是”：先卸载旧版再重新安装（保留个人配置）' + #13#10 +
             '• 点击“否”：直接覆盖升级' + #13#10 +
             '• 点击“取消”：退出安装';
      Choice := MsgBox(Msg, mbConfirmation, MB_YESNOCANCEL);
      if Choice = IDYES then
      begin
        StopRunningWinPod();
        if not Exec(UninstExe, '/VERYSILENT /NORESTART /KEEPDATA', '', SW_SHOW, ewWaitUntilTerminated, Code) or (Code <> 0) then
        begin
          MsgBox('旧版本卸载未完成（退出码 ' + IntToStr(Code) + '），安装已取消。', mbError, MB_OK);
          Result := False;
        end;
      end
      else if Choice = IDCANCEL then
      begin
        Result := False;
      end;
    end;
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
      Req.Open('HEAD', WinPodLatestUrl, False);
      Req.SetTimeouts(4000, 4000, 4000, 4000);
      Req.Option(6) := False;
      Req.Send('');

      Location := '';
      if (Req.Status >= 300) and (Req.Status < 400) then
        Location := Req.GetResponseHeader('Location');
      if Location = '' then
        Location := WinPodLatestUrl;

      RemoteVer := ExtractTagVersion(Location);
      if (RemoteVer <> '') and StrToVersion(RemoteVer, RemotePacked) and StrToVersion('{#AppVersion}', LocalPacked) then
      begin
        if ComparePackedVersion(RemotePacked, LocalPacked) > 0 then
        begin
          UpdateHintLabel.Caption := '发现线上新版本 v' + RemoteVer + '（当前安装包 v{#AppVersion}）。';
          if MsgBox('发现线上新版本 v' + RemoteVer + '（当前安装包为 v{#AppVersion}）。' + #13#10 +
                    '是否打开 GitHub 发布页下载最新版？' + #13#10#13#10 +
                    '提示：中国大陆若无法直连 GitHub，请先开启代理后下载。', mbConfirmation, MB_YESNO) = IDYES then
          begin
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
  UpdateHintLabel.Caption := '当前版本：v{#AppVersion}。若遇 SmartScreen 提示，点“更多信息 → 仍要运行”即可。';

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
    StatusLbl.Caption := '本机状态：未检测到 VB-CABLE。不安装也可直接点击“下一步”装好 WinPod，使用免虚拟声卡直连听歌/看视频。';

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
    '3. 安装完成后重启一次电脑，再在 WinPod“设置 → 音频”中选用即可。' + #13#10#13#10 +
    '注：因 VB-Audio 许可协议限制，第三方安装包不可直接内置分发其驱动文件。';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningWinPod();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningWinPod();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunVal, AppPath, DataDir: string;
  KeepData: Boolean;
  I: Integer;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    AppPath := Lowercase(ExpandConstant('{app}'));
    if RegQueryStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'WinPod', RunVal) then
    begin
      if Pos(AppPath, Lowercase(RunVal)) > 0 then
        RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'WinPod');
    end;

    KeepData := False;
    for I := 1 to ParamCount do
    begin
      if CompareText(ParamStr(I), '/KEEPDATA') = 0 then
        KeepData := True;
    end;

    if (not UninstallSilent()) and (not KeepData) then
    begin
      DataDir := ExpandConstant('{localappdata}\WinPod');
      if DirExists(DataDir) then
      begin
        if MsgBox('是否同时清理个人配置、均衡器规则与音箱配对记录？' + #13#10 + '目录：' + DataDir,
                  mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        begin
          DelTree(DataDir, True, True, True);
        end;
      end;
    end;
  end;
end;
