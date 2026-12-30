; Windows 安裝程式（Inno Setup 6）。由 scripts\package-windows.ps1 呼叫，傳入 Version、Source（發布資料夾）與 FileList。
; 只裝給目前使用者，不需要系統管理員權限。TestBuild 用另一個 AppId，不碰正式安裝與開機啟動。

#ifdef TestBuild
  #define Id "358D2ABB-7379-4AEF-AB29-D7EADEF77274"
  #define Name "keywarden (test)"
  #define Suffix "-test"
  #define WaitSeconds 8
#else
  #define Id "8AC3BC58-9C5B-4F2F-A582-5FA7FDD430A1"
  #define Name "keywarden"
  #define Suffix ""
  #define WaitSeconds 30
#endif

[Setup]
AppId={{{#Id}}
AppName={#Name}
AppVersion={#Version}
AppPublisher=Kerry Huang
DefaultDirName={localappdata}\Programs\keywarden{#Suffix}
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\Keywarden.App\Assets\app.ico
UninstallDisplayIcon={app}\Keywarden.exe
OutputDir=..\artifacts
OutputBaseFilename=keywarden-{#Version}-win-x64-setup{#Suffix}
WizardStyle=modern
#ifdef TestBuild
Compression=zip/1
SetupLogging=yes
#endif
; keywarden 要自己結束，才能寫完紀錄並清掉金鑰；kw 可能正被 Claude Code 使用，不能關
CloseApplications=no
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zhtw"; MessagesFile: "ChineseTraditional.isl"

[CustomMessages]
en.StillRunning=keywarden is still running. Quit it from the tray icon menu first, then try again.
zhtw.StillRunning=keywarden 還在執行。請先從系統匣圖示的選單結束它，再試一次。
en.CannotReplace=The files of the previous version can't be replaced. Restart the computer, then try again.
zhtw.CannotReplace=無法替換舊版的檔案。請重新開機後再試一次。
en.Launch=Start keywarden
zhtw.Launch=立即執行 keywarden

[Files]
Source: "{#FileList}"; DestName: "files.txt"; Flags: dontcopy
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[UninstallDelete]
Type: filesandordirs; Name: "{app}\old-??????????????"

#ifndef TestBuild
[Icons]
Name: "{autoprograms}\keywarden"; Filename: "{app}\Keywarden.exe"

[Registry]
; 安裝時不寫入；解除安裝時移除程式自己設的「開機時啟動」
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Keywarden"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\Keywarden.exe"; Description: "{cm:Launch}"; Flags: nowait postinstall skipifsilent
#endif

[Code]
const
  Running = 'keywarden-running'; // 與 Program.cs 一致
  Installing = 'keywarden-installing';
  Unfinished = 'unfinished'; // 與 UpdateInstaller.RemoveOld 一致

var
  AppDir, OldDir: String;
  Installed: Boolean;
  Busy: THandle;

function CreateMutexW(Attributes: Cardinal; Owner: BOOL; Name: String): THandle; external 'CreateMutexW@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

// 換檔期間不讓 keywarden 啟動；換完要先放開才能重開它
procedure ReleaseBusy;
begin
  if Busy <> 0 then CloseHandle(Busy);
  Busy := 0;
end;

// 只搬這個安裝檔會放的檔案，不動資料夾裡的其他東西。執行中的 kw.exe 也能搬，搬走後照常運作。
function MoveFiles(const Source, Target: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := LoadStringsFromFile(ExpandConstant('{tmp}\files.txt'), Names);
  for I := 0 to GetArrayLength(Names) - 1 do
    if FileExists(Source + '\' + Names[I]) then begin
      ForceDirectories(ExtractFileDir(Target + '\' + Names[I]));
      DeleteFile(Target + '\' + Names[I]);
      if not RenameFile(Source + '\' + Names[I], Target + '\' + Names[I]) then Result := False;
    end;
end;

procedure RestoreOld;
begin
  if (OldDir = '') or Installed then exit;
  // 有檔案移不回去時保留 OldDir，不能把唯一的一份刪掉
  if MoveFiles(OldDir, AppDir) then DelTree(OldDir, True, True, True) else Log('還原不完整，舊檔留在 ' + OldDir);
  OldDir := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  I: Integer;
begin
  Result := '';
  AppDir := ExpandConstant('{app}');
  // 先持有再檢查，和 Program.cs 相反，兩邊才不會同時通過
  Busy := CreateMutexW(0, False, Installing);
  // 自動更新時 keywarden 正在結束，等它寫完；使用者自己執行安裝檔時直接請他結束
  if WizardSilent then
    for I := 1 to {#WaitSeconds} * 10 do begin
      if not CheckForMutexes(Running) then break;
      Sleep(100);
    end;
  if CheckForMutexes(Running) then begin
    Result := CustomMessage('StillRunning');
    ReleaseBusy;
    exit;
  end;
  if not FileExists(AppDir + '\Keywarden.exe') then exit;
  // Inno 安裝失敗時不會還原已覆蓋的檔案，所以先整批移開，失敗再移回來
  ExtractTemporaryFile('files.txt');
  OldDir := AppDir + '\old-' + GetDateTimeString('yyyymmddhhnnss', #0, #0);
  // 完成前一直留著這個標記，keywarden 才不會把可能是唯一一份的舊檔清掉
  if not (ForceDirectories(OldDir) and SaveStringToFile(OldDir + '\' + Unfinished, '', False) and MoveFiles(AppDir, OldDir)) then begin
    RestoreOld;
    Result := CustomMessage('CannotReplace');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Found: TFindRec;
begin
  if CurStep <> ssPostInstall then exit;
  Installed := True;
  // 新版已完整，之前沒還原成功的也用不到了
  if FindFirst(AppDir + '\old-??????????????', Found) then
    try
      repeat DeleteFile(AppDir + '\' + Found.Name + '\' + Unfinished); until not FindNext(Found);
    finally
      FindClose(Found);
    end;
  // 還在執行的 kw.exe 刪不掉，由 keywarden 下次啟動時清除
  if OldDir <> '' then DelTree(OldDir, True, True, True);
  ReleaseBusy;
end;

// [Run] 只在成功時執行；自動更新不論成敗都要重開，所以放這裡。參數與 UpdateService.Describe 一致。
procedure DeinitializeSetup;
var
  Code: Integer;
  Outcome: String;
begin
  RestoreOld;
  ReleaseBusy;
  if (AppDir = '') or (ExpandConstant('{param:RELAUNCH|0}') <> '1') then exit;
  if Installed then Outcome := '--updated={#Version}' else Outcome := '--update-failed';
  Exec(AppDir + '\Keywarden.exe', Outcome, AppDir, SW_SHOWNORMAL, ewNoWait, Code);
end;

function InitializeUninstall: Boolean;
begin
  Result := not CheckForMutexes(Running);
  if not Result then SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_OK, IDOK);
end;
