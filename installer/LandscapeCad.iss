#define Title "LandscapeCad 绿化插件"
#define Device "LandscapeCad PDF.pc3"
#define Paper "LandscapeCad PDF.pmp"
#ifdef TestRoot
  #define Bundle TestRoot + "\LandscapeCad2023.bundle"
  #define InstallId "LandscapeCad.Lab." + LabId
#else
  #define Bundle "{userappdata}\Autodesk\ApplicationPlugins\LandscapeCad2023.bundle"
  #define InstallId "LandscapeCad.AutoCAD2023"
#endif

[Setup]
AppId={#InstallId}
#ifdef TestRoot
AppName={#Title} 测试
#else
AppName={#Title}
#endif
AppVersion={#Version}
AppVerName={#Title}
AppPublisher=LandscapeCad
AppPublisherURL=https://github.com/Hett0000/LandscapeCad
AppUpdatesURL=https://github.com/Hett0000/LandscapeCad/releases/latest
VersionInfoVersion={#Version}.0
VersionInfoDescription=LandscapeCad 绿化插件安装程序
UninstallDisplayName={#Title}  ·  AutoCAD 2020–2026
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
DefaultDirName={#Bundle}
UsePreviousAppDir=no
UninstallFilesDir={app}\Maintenance
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=no
AllowNoIcons=yes
CloseApplications=no
RestartApplications=no
WizardStyle=modern
WizardSizePercent=114,120
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutDir}
OutputBaseFilename=LandscapeCad-{#Version}-AutoCAD2020-2026-Setup
SetupLogging=no
Uninstallable=yes

[Languages]
Name: "zh"; MessagesFile: "compiler:Default.isl"
#include "Messages.iss"

[Files]
Source: "{#Stage}\Contents\Windows\*"; DestDir: "{app}\Contents\Windows"; Excludes: "\*.dll,\Data\*,\H2C\*"; Flags: ignoreversion recursesubdirs
Source: "{#Stage}\Contents\Windows\*.dll"; DestDir: "{app}\Contents\Windows"; Flags: ignoreversion; Check: IncludesBand(2021,2024)
Source: "{#Stage}\Contents\Windows\Data\*"; DestDir: "{app}\Contents\Windows\Data"; Flags: ignoreversion recursesubdirs skipifsourcedoesntexist; Check: IncludesBand(2021,2024)
Source: "{#Stage}\Contents\Windows\H2C\*"; DestDir: "{app}\Contents\Windows\H2C"; Flags: ignoreversion recursesubdirs; Check: IncludesBand(2021,2024)
Source: "{#Stage}\Contents\R23\*"; DestDir: "{app}\Contents\R23"; Flags: ignoreversion recursesubdirs; Check: SelectedYear(2020)
Source: "{#Stage}\Contents\R25\*"; DestDir: "{app}\Contents\R25"; Flags: ignoreversion recursesubdirs; Check: IncludesBand(2025,2026)
Source: "{tmp}\PackageContents.xml"; DestDir: "{app}"; Flags: external ignoreversion; ExternalSize: 4096
#include "Plotters.iss"

#ifndef TestRoot
[Icons]
Name: "{userprograms}\LandscapeCad\使用说明"; Filename: "{app}\Contents\Windows\使用说明.txt"
Name: "{userprograms}\LandscapeCad\插件目录"; Filename: "{app}\Contents"
Name: "{userprograms}\LandscapeCad\卸载绿化插件"; Filename: "{uninstallexe}"
#endif

[Run]
Filename: "{app}\Contents\Windows\使用说明.txt"; Description: "查看使用说明与打印机配置"; Flags: postinstall shellexec skipifsilent unchecked

[UninstallDelete]
Type: files; Name: "{app}\Maintenance\plotters.txt"

[Code]
const
  DeviceName = '{#Device}';
  PaperName = '{#Paper}';
  SetupKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#InstallId}_is1';
var
  Home: TWizardPage;
  ConfigDirs, DescDirs: array[2020..2026] of String;
  RemoveButton: TNewButton;
  InstallStatus: TNewStaticText;
  ReadyPaths: TNewMemo;
  ChosenYears: String;
  Removed, Removing, Installed: Boolean;
  HostError: String;

#include "HostDetection.iss"
#include "Manifest.iss"

function CadRunning: Boolean;
var Locator, Service, Items: Variant;
begin
  Result := False;
#ifndef TestRoot
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Items := Service.ExecQuery('SELECT Name FROM Win32_Process WHERE Name="acad.exe" OR Name="accoreconsole.exe"');
    Result := Items.Count > 0;
  except
    Log('Process discovery unavailable. Windows file locking still applies.');
  end;
#endif
end;

function RemovalProgram: String;
var Dir, FileName, Registered: String;
begin
  Dir:=ExpandConstant('{#Bundle}\Maintenance\');
  Result:=Dir+'unins000.exe';
  if RegQueryStringValue(HKCU64,SetupKey,'UninstallString',Registered) then
  begin
    Registered:=RemoveQuotes(Registered);
    FileName:=ExtractFileName(Registered);
    if (CompareText(ExtractFilePath(Registered),Dir)=0) and
       (Length(FileName)=12) and (CompareText(Copy(FileName,1,5),'unins')=0) and
       (StrToIntDef(Copy(FileName,6,3),-1)>=0) and (CompareText(ExtractFileExt(FileName),'.exe')=0) then
      Result:=Dir+FileName;
  end;
  if not FileExists(Result) or not FileExists(ChangeFileExt(Result,'.dat')) then Result:='';
end;

function InitializeSetup: Boolean;
begin
  if (ExpandConstant('{param:FROMCAD|0}')='1') and not WizardSilent then
    MsgBox('新版安装包已下载。请先保存全部图纸，关闭 AutoCAD 和天正，并等待后台打印完成。'+#13#10+
           '安装程序将保持打开，退出 CAD 后即可继续更新。',mbInformation,MB_OK);
  DetectHosts;
  Result:=(HostError='') or not WizardSilent;
  if not Result then SuppressibleMsgBox(HostError,mbError,MB_OK,IDOK);
end;

procedure RefreshMaintenance;
var InstalledVersion: String;
begin
  RemoveButton.Enabled:=RemovalProgram<>'';
  RemoveButton.Visible:=RemoveButton.Enabled;
  if RemoveButton.Enabled then
  begin
    if not RegQueryStringValue(HKCU64,SetupKey,'DisplayVersion',InstalledVersion) then
      InstalledVersion:='';
    InstallStatus.Caption:='已安装 LandscapeCad '+InstalledVersion;
    WizardForm.NextButton.Caption:='更新或修复';
  end else if Removed then
  begin
    if HostError='' then InstallStatus.Caption:='卸载完成，可继续安装或关闭窗口。'
    else InstallStatus.Caption:='卸载完成，可关闭窗口。';
    WizardForm.NextButton.Caption:='继续安装';
    WizardForm.CancelButton.Caption:='关闭';
  end else
  begin
    InstallStatus.Caption:='首次安装   ·   插件及 PDF 绘图仪';
    WizardForm.NextButton.Caption:='下一步';
  end;
  SelectionChanged(nil);
  if HostError<>'' then WizardForm.CancelButton.Caption:='关闭';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result:=(CurPageID<>Home.ID) or ((HostError='') and not Removing and IncludesBand(2020,2026));
end;

procedure RemoveInstalled(Sender: TObject);
var ProgramPath: String; Status, I: Integer;
begin
  ProgramPath:=RemovalProgram;
  if Removing or (ProgramPath='') then exit;
  if CadRunning then
  begin
    MsgBox('请先保存图纸并退出 AutoCAD、天正和后台打印，再点击卸载。',mbInformation,MB_OK);
    exit;
  end;
  if MsgBox('确定卸载当前用户已安装的 LandscapeCad 绿化插件吗？'+#13#10+#13#10+
    '将移除插件及安装时新增且未改动的绘图仪文件。个人设置、原有或修改过的绘图仪配置会保留。'+#13#10+
    '卸载后可在本窗口继续安装。',mbConfirmation,MB_YESNO or MB_DEFBUTTON2)<>IDYES then exit;
  Removing:=True;
  RemoveButton.Enabled:=False;
  WizardForm.NextButton.Enabled:=False;
  WizardForm.CancelButton.Enabled:=False;
  InstallStatus.Caption:='正在卸载，请稍候…';
  WizardForm.Refresh;
  try
    if not Exec(ProgramPath,'/VERYSILENT /NORESTART /SUPPRESSMSGBOXES','',SW_HIDE,ewWaitUntilTerminated,Status) then
      MsgBox('无法启动卸载程序。请通过 Windows 已安装的应用卸载。',mbError,MB_OK)
    else begin
      { Inno can transfer control to its temporary copy before the original process exits. }
      for I:=1 to 200 do
      begin
        if (Status<>0) or (not FileExists(ProgramPath) and not RegKeyExists(HKCU64,SetupKey)) then break;
        Sleep(100);
      end;
      Removed:=(Status=0) and not FileExists(ProgramPath) and not RegKeyExists(HKCU64,SetupKey) and
        not FileExists(ExpandConstant('{#Bundle}\PackageContents.xml')) and
        not FileExists(ExpandConstant('{#Bundle}\Contents\Windows\LandscapeCad.dll'));
      if not Removed then
        MsgBox('未能确认卸载完成。请检查是否有文件被占用，关闭 CAD 后再试。',mbError,MB_OK);
    end;
  finally
    Removing:=False;
    WizardForm.CancelButton.Enabled:=True;
    RefreshMaintenance;
  end;
end;

function ProfileDirs(Y: Integer; const Key: String): Boolean;
var Pc, Pm: String;
begin
  Result := RegQueryStringValue(HKCU,Key,'PrinterConfigDir',Pc) and
    RegQueryStringValue(HKCU,Key,'PrinterDescDir',Pm) and
    (Length(Pc)>3) and (Length(Pm)>3) and (Pc[2]=':') and (Pm[2]=':') and
    DirExists(Pc) and DirExists(Pm);
  if Result then begin ConfigDirs[Y]:=Pc; DescDirs[Y]:=Pm; end;
end;

procedure FindPlotters(Y: Integer);
var Products, Profiles: TArrayOfString; Root, Key, Selected: String;
    I,J: Integer; Data: TFindRec; AcadKey: String;
begin
  ConfigDirs[Y]:='';
  DescDirs[Y]:='';
  AcadKey:='Software\Autodesk\AutoCAD\R'+Releases[Y];
#ifdef TestRoot
  ConfigDirs[Y]:='{#TestRoot}\模拟用户\'+IntToStr(Y)+'\Plotters';
  DescDirs[Y]:=ConfigDirs[Y]+'\PMP Files';
  exit;
#endif
  if RegGetSubkeyNames(HKCU,AcadKey,Products) then
    for I:=0 to GetArrayLength(Products)-1 do
    begin
      Key:=AcadKey+'\'+Products[I]+'\Profiles';
      if RegQueryStringValue(HKCU,Key,'',Selected) and ProfileDirs(Y,Key+'\'+Selected+'\General') then exit;
      if RegGetSubkeyNames(HKCU,Key,Profiles) then
        for J:=0 to GetArrayLength(Profiles)-1 do
          if ProfileDirs(Y,Key+'\'+Profiles[J]+'\General') then exit;
    end;
  Root:=ExpandConstant('{userappdata}\Autodesk\AutoCAD ')+IntToStr(Y)+'\R'+Releases[Y]+'\';
  if FindFirst(Root+'*',Data) then
  try
    repeat
      if (Data.Name<>'.') and (Data.Name<>'..') and DirExists(Root+Data.Name+'\Plotters') then
      begin
        ConfigDirs[Y]:=Root+Data.Name+'\Plotters';
        DescDirs[Y]:=ConfigDirs[Y]+'\PMP Files';
        exit;
      end;
    until not FindNext(Data);
  finally
    FindClose(Data);
  end;
end;

procedure InitializeWizard;
var Y, L, W, B, Gap, Total: Integer; Paths: TPanel;
begin
  Total:=0;
  for Y:=2020 to 2026 do if Releases[Y]<>'' then Total:=Total+1;
  if (Total<=2) and (AcadSummary='') then
    WizardForm.ClientHeight:=WizardForm.ClientHeight-ScaleY(55)
  else if Total<=4 then WizardForm.ClientHeight:=WizardForm.ClientHeight-ScaleY(25);
  Home:=CreateCustomPage(wpWelcome,'LandscapeCad  {#Version}',
    '勾选需要启用插件和 PDF 绘图仪的 AutoCAD 版本，可多选。');
  L:=WizardForm.InnerNotebook.Left;
  W:=Home.SurfaceWidth;
  WizardForm.WizardSmallBitmapImage.Visible:=False;
  WizardForm.PageNameLabel.Font.Size:=13;
  WizardForm.PageNameLabel.Font.Color:=$005B5500;
  WizardForm.PageNameLabel.SetBounds(L,ScaleY(6),W,ScaleY(24));
  WizardForm.PageDescriptionLabel.Font.Color:=$006B6051;
  WizardForm.PageDescriptionLabel.SetBounds(L,ScaleY(34),W,ScaleY(20));
  B:=ScaleX(88);
  Gap:=ScaleX(8);
  WizardForm.CancelButton.Width:=B;
  WizardForm.CancelButton.Left:=L+W-B;
  WizardForm.NextButton.Width:=B;
  WizardForm.NextButton.Left:=WizardForm.CancelButton.Left-B-Gap;
  WizardForm.BackButton.Width:=B;
  WizardForm.BackButton.Left:=WizardForm.NextButton.Left-B-Gap;
  WizardForm.ReadyMemo.Visible:=False;
  Paths:=BlockPanel(WizardForm.ReadyPage,ScaleY(32),Home.SurfaceHeight-ScaleY(37),$00F9F7F5);
  ReadyPaths:=TNewMemo.Create(WizardForm);
  ReadyPaths.Parent:=Paths;
  ReadyPaths.SetBounds(ScaleX(12),ScaleY(8),W-ScaleX(24),Paths.Height-ScaleY(16));
  ReadyPaths.ReadOnly:=True;
  ReadyPaths.WordWrap:=True;
  ReadyPaths.Color:=Paths.Color;
  ReadyPaths.Font.Color:=$003C3120;
  ReadyPaths.BorderStyle:=bsNone;
  ReadyPaths.ScrollBars:=ssVertical;
  ShowHosts;
  for Y:=2020 to 2026 do
    if Releases[Y]<>'' then FindPlotters(Y);
  RemoveButton:=TNewButton.Create(Home);
  RemoveButton.Parent:=WizardForm;
  RemoveButton.Visible:=False;
  RemoveButton.Caption:='卸载已安装版本';
  RemoveButton.OnClick:=@RemoveInstalled;
  RemoveButton.SetBounds(L,WizardForm.NextButton.Top,B,WizardForm.NextButton.Height);
end;

procedure FinishLayout;
var L,W: Integer; Heading,Line: TNewStaticText;
begin
  L:=WizardForm.InnerNotebook.Left;
  W:=Home.SurfaceWidth;
  WizardForm.WizardBitmapImage2.Visible:=False;
  WizardForm.FinishedHeadingLabel.Font.Size:=13;
  WizardForm.FinishedHeadingLabel.Font.Color:=$005B5500;
  WizardForm.FinishedHeadingLabel.SetBounds(L,ScaleY(15),W,ScaleY(25));
  WizardForm.FinishedLabel.AutoSize:=False;
  WizardForm.FinishedLabel.Caption:='LandscapeCad {#Version}    ·    AutoCAD '+ChosenYears;
  WizardForm.FinishedLabel.Font.Color:=$006B6051;
  WizardForm.FinishedLabel.SetBounds(L,ScaleY(46),W,ScaleY(28));
  BlockPanel(WizardForm.FinishedPage,ScaleY(76),1,$00EBE6DF).Left:=L;
  Heading:=CaptionAt('开始绘图',ScaleY(99));
  Heading.Parent:=WizardForm.FinishedPage;
  Heading.Left:=L;
  Line:=CaptionAt('启动 AutoCAD 或天正并打开图纸。若侧栏已关闭，输入 LANDSCAPECAD 即可打开。',ScaleY(123));
  Line.Parent:=WizardForm.FinishedPage;
  Line.Font.Style:=[];
  Line.Left:=L;
  Heading:=CaptionAt('输出 PDF',ScaleY(169));
  Heading.Parent:=WizardForm.FinishedPage;
  Heading.Left:=L;
  Line:=CaptionAt('在打印设备中选择 LandscapeCad PDF.pc3，支持 85 种标准及加长图幅。',ScaleY(193));
  Line.Parent:=WizardForm.FinishedPage;
  Line.Font.Style:=[];
  Line.Left:=L;
  WizardForm.RunList.SetBounds(L,ScaleY(251),W,ScaleY(44));
  WizardForm.NextButton.Left:=L+W-WizardForm.NextButton.Width;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep=ssPostInstall then Installed:=True;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  RemoveButton.Visible:=False;
  if CurPageID=Home.ID then RefreshMaintenance
  else if Removed then WizardForm.CancelButton.Caption:=SetupMessage(msgButtonCancel);
  if CurPageID=wpReady then
  begin
    WizardForm.ReadyMemo.Visible:=False;
    WizardForm.ReadyLabel.Font.Style:=[fsBold];
    WizardForm.ReadyLabel.Font.Color:=$003C3120;
    WizardForm.ReadyLabel.Caption:='安装版本    AutoCAD '+ChosenYears;
    ReadyPaths.SelStart:=0;
  end;
  if (CurPageID=wpFinished) and Installed and WizardForm.RunList.Visible then FinishLayout;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if Removing then Cancel:=False
  else if (Removed or (HostError<>'')) and (CurPageID=Home.ID) then Confirm:=False;
end;

function HasProfile(Y: Integer): Boolean;
begin
  Result:=SelectedYear(Y) and (ConfigDirs[Y]<>'') and (DescDirs[Y]<>'');
end;

function PlotDir(Param: String): String;
var Y: Integer;
begin
  Y:=StrToInt(Copy(Param,1,4));
  Result:=ExpandConstant('{app}');
  if HasProfile(Y) then
    if Copy(Param,5,1)='0' then Result:=ConfigDirs[Y] else Result:=DescDirs[Y];
end;

function UpdateReadyMemo(Space, NewLine, UserInfo, DirInfo, TypeInfo, Components, GroupInfo, Tasks: String): String;
var Y: Integer; Years: String;
begin
  Years:='';
  for Y:=2020 to 2026 do
    if SelectedYear(Y) then
    begin
      if Years<>'' then Years:=Years+'、';
      Years:=Years+IntToStr(Y);
    end;
  ChosenYears:=Years;
  Result:='安装内容    绿化插件 {#Version}、H2C 工具及线图案'+NewLine+
    '绘图设备    LandscapeCad PDF（85 种图幅）'+NewLine+NewLine+
    '插件目录'+NewLine+Space+ExpandConstant('{app}');
  for Y:=2020 to 2026 do
    if SelectedYear(Y) then
    begin
      Result:=Result+NewLine+NewLine+'AutoCAD '+IntToStr(Y)+'    ·    绘图仪目录';
      if HasProfile(Y) then Result:=Result+NewLine+Space+'PC3    '+ConfigDirs[Y]+
        NewLine+Space+'PMP    '+DescDirs[Y]
      else Result:=Result+'  ·  未找到打印配置，首次使用出图功能时创建。';
    end;
  ReadyPaths.Text:=Result;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result:='';
  if HostError<>'' then Result:=HostError
  else if not IncludesBand(2020,2026) then Result:='请至少勾选一个 AutoCAD 版本。'
  else if CadRunning then Result:='请保存图纸并关闭所有 AutoCAD、天正和后台打印进程，然后重试。'
  else if (FileExists(ExpandConstant('{app}\PackageContents.xml')) or
           FileExists(ExpandConstant('{app}\Contents\Windows\LandscapeCad.dll'))) and
          (RemovalProgram='') then
    Result:='插件目录已存在且不属于此安装程序。请先核对目录内容，避免覆盖。'
  else if not SaveStringsToUTF8File(ExpandConstant('{tmp}\PackageContents.xml'),[SelectedManifest],False) then
    Result:='无法生成所选 CAD 版本的加载清单。';
end;

function Ledger: String;
begin
  Result:=ExpandConstant('{app}\Maintenance\plotters.txt');
end;

function PlotFile(Y, Index: Integer): String;
var Name: String;
begin
  if Index=0 then Name:=DeviceName else Name:=PaperName;
  Result:=AddBackslash(PlotDir(IntToStr(Y)+IntToStr(Index)))+Name;
end;

function NewPlotFile(Y, Index: Integer): Boolean;
begin
  Result:=False;
  if HasProfile(Y) then Result:=not FileExists(PlotFile(Y,Index));
end;

procedure Remember(Y, Index: Integer);
begin
  if not ForceDirectories(ExtractFileDir(Ledger)) or
     not SaveStringsToUTF8File(Ledger,[PlotFile(Y,Index)],True) then
    RaiseException('无法保存绘图仪安装记录。');
end;

function InitializeUninstall: Boolean;
begin
  Result:=not CadRunning;
  if not Result then
    SuppressibleMsgBox('请先保存图纸，退出 AutoCAD、天正和后台打印，再重新卸载。',mbError,MB_OK,IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Files: TArrayOfString; I: Integer; Expected, Name: String;
begin
  if CurUninstallStep<>usUninstall then exit;
  if not LoadStringsFromFile(Ledger,Files) then exit;
  for I:=0 to GetArrayLength(Files)-1 do
  begin
    Name:=ExtractFileName(Files[I]);
    if Name=DeviceName then Expected:='{#DeviceHash}'
    else if Name=PaperName then Expected:='{#PaperHash}'
    else continue;
    try
      if FileExists(Files[I]) and (CompareText(GetSHA256OfFile(Files[I]),Expected)=0) then
        if not DeleteFile(Files[I]) then Log('Unable to remove '+Files[I]);
    except
      Log('Preserved unreadable file '+Files[I]);
    end;
  end;
end;
