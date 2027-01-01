var
  AcadSummary, TangentSummary: String;
  TargetFound: Boolean;
  Releases: array[2020..2026] of String;
  YearBoxes: array[2020..2026] of TNewCheckBox;
  Notice, CountText: TNewStaticText;

#include "HostCatalog.iss"

procedure CheckAcad(Items: TStringList; const Dir: String);
var High, Low: Cardinal; Release, Year, LabelText: String;
begin
  if (Dir='') or not FileExists(AddBackslash(Dir)+'acad.exe') then exit;
  if not GetVersionNumbers(AddBackslash(Dir)+'acdbmgd.dll',High,Low) then exit;
  Release:=IntToStr(High shr 16)+'.'+IntToStr(High and 65535);
  Year:=AcadYear(Release);
  LabelText:='AutoCAD '+Year;
  if Year='' then
  begin
    Year:=ExtractFileName(RemoveBackslashUnlessRoot(Dir));
    if Pos('AUTOCAD ',Uppercase(Year))=1 then LabelText:=Copy(Year,1,48);
  end;
  LabelText:=LabelText+'    ·    R'+Release;
  if AcadYear(Release)<>'' then
  begin
#ifdef TestRoot
    if ExpandConstant('{param:LabNoTarget|0}')='1' then exit;
#endif
    if ((High shr 16)<25) and not IsDotNetInstalled(net48,0) then
      LabelText:=LabelText+'    ·    缺少 .NET Framework 4.8'
    else begin
      TargetFound:=True;
      Releases[StrToInt(Year)]:=Release;
      exit;
    end;
  end else LabelText:=LabelText+'    ·    本安装包不适用';
  if Items.IndexOf(LabelText)<0 then Items.Add(LabelText);
end;

procedure ScanAcad(Items: TStringList);
var Branches, Products: TArrayOfString; I,J: Integer; Key, Dir, Root: String; F: TFindRec;
begin
  Root:='Software\Autodesk\AutoCAD';
  if RegGetSubkeyNames(HKLM64,Root,Branches) then
    for I:=0 to GetArrayLength(Branches)-1 do
    begin
      Key:=Root+'\'+Branches[I];
      if RegGetSubkeyNames(HKLM64,Key,Products) then
        for J:=0 to GetArrayLength(Products)-1 do
          if RegQueryStringValue(HKLM64,Key+'\'+Products[J],'AcadLocation',Dir) then
            CheckAcad(Items,Dir);
    end;
  Root:=ExpandConstant('{commonpf64}\Autodesk\');
  if FindFirst(Root+'AutoCAD *',F) then
  try
    repeat
      CheckAcad(Items,Root+F.Name);
    until not FindNext(F);
  finally
    FindClose(F);
  end;
end;

function TangentLabel(Product, Version: String): String;
var P: Integer;
begin
  if CompareText(Product,'TArch')=0 then Product:='天正建筑'
  else Product:='天正 '+Product;
  Version:=Uppercase(Version);
  StringChangeEx(Version,' V','V',True);
  P:=Pos('V',Version);
  if P>1 then
  begin
    if Copy(Version,1,1)<>'T' then Version:='T'+Version;
    StringChangeEx(Version,'V',' V',True);
  end;
  Result:=Product+' '+Version;
end;

procedure CheckTangent(Items, Seen: TStringList; Dir, Product, Version: String);
var Core, Known, LabelText, Suffix, Series: String; P, Major, Y: Integer; InUse, Found: Boolean;
begin
  if Dir='' then exit;
  Dir:=RemoveBackslashUnlessRoot(Dir);
  if (Seen.IndexOf(Dir)>=0) or not FileExists(Dir+'\TGStart.exe') then exit;
  Seen.Add(Dir);
  if Product='' then
  begin
    Product:=ExtractFileName(Dir);
    P:=Pos('T2',Uppercase(Product));
    if P=0 then P:=Pos('T3',Uppercase(Product));
    if P>1 then
    begin
      Version:=Copy(Product,P,Length(Product));
      Product:=Copy(Product,1,P-1);
    end;
  end;
  Found:=False;
  Suffix:='';
  for Major:=23 to 25 do
  begin
    Series:=IntToStr(Major);
    Core:=Dir+'\sys'+Series+'x64\tch_kernal.arx';
    if not FileExists(Core) then continue;
    Found:=True;
    InUse:=False;
    for Y:=2020 to 2026 do
      if Copy(Releases[Y],1,2)=Series then InUse:=True;
    if not InUse then continue;
    Known:='';
    try
      Known:=TangentVersion(Series,GetSHA256OfFile(Core));
    except
      Log('Cannot verify Tangent core in '+Dir);
    end;
    if Version='' then Version:=Known;
    Suffix:=Suffix+'    ·    R'+Series;
    if Known='' then Suffix:=Suffix+' 核心未验证'
    else if TangentLabel(Product,Version)<>TangentLabel(Product,Known) then
      Suffix:=Suffix+' 核心与登记版本不同'
    else Suffix:=Suffix+' 核心匹配';
  end;
  if not Found then exit;
  if Suffix='' then Suffix:='    ·    未匹配本机 CAD';
  LabelText:=TangentLabel(Product,Version)+Suffix;
  if Items.IndexOf(LabelText)<0 then Items.Add(LabelText);
end;

procedure ScanTangentRegistry(Hive: Integer; Items, Seen: TStringList);
var Products, Versions: TArrayOfString; Key, Dir: String; I,J: Integer;
begin
  if not RegGetSubkeyNames(Hive,'Software\Tangent',Products) then exit;
  for I:=0 to GetArrayLength(Products)-1 do
  begin
    Key:='Software\Tangent\'+Products[I];
    if RegGetSubkeyNames(Hive,Key,Versions) then
      for J:=0 to GetArrayLength(Versions)-1 do
        if RegQueryStringValue(Hive,Key+'\'+Versions[J],'Location',Dir) then
          CheckTangent(Items,Seen,Dir,Products[I],Versions[J]);
  end;
end;

procedure ScanTangent(Items, Seen: TStringList);
var Root: String; F: TFindRec;
begin
#ifdef TestRoot
  if ExpandConstant('{param:LabNoTangent|0}')='1' then exit;
#endif
  ScanTangentRegistry(HKLM64,Items,Seen);
  ScanTangentRegistry(HKLM32,Items,Seen);
  ScanTangentRegistry(HKCU,Items,Seen);
  Root:=ExpandConstant('{sd}\Tangent\');
  if FindFirst(Root+'*',F) then
  try
    repeat
      if (F.Name<>'.') and (F.Name<>'..') then
        CheckTangent(Items,Seen,Root+F.Name,'','');
    until not FindNext(F);
  finally
    FindClose(F);
  end;
end;

procedure DetectHosts;
var Items, Seen: TStringList;
begin
  Items:=TStringList.Create;
  Seen:=TStringList.Create;
  try
    Items.Sorted:=True;
    ScanAcad(Items);
#ifdef TestRoot
    if ExpandConstant('{param:LabAllHosts|0}')='1' then SimulateAllHosts;
#endif
    AcadSummary:=Trim(Items.Text);
    if (AcadSummary='') and not TargetFound then AcadSummary:='未检测到 AutoCAD。';
    Items.Clear;
    ScanTangent(Items,Seen);
    TangentSummary:=Trim(Items.Text);
    if TangentSummary='' then TangentSummary:='未检测到天正，仍可单独使用 AutoCAD。';
  finally
    Seen.Free;
    Items.Free;
  end;
  if not TargetFound then
    HostError:='未检测到可用的 AutoCAD 2020–2026 x64。请核对 CAD 版本及运行环境。';
end;

function BlockPanel(ParentControl: TWinControl; Y,H: Integer; Background: TColor): TPanel;
begin
  Result:=TPanel.Create(Home);
  Result.Parent:=ParentControl;
  Result.BevelOuter:=bvNone;
  Result.ParentBackground:=False;
  Result.Color:=Background;
  Result.SetBounds(0,Y,Home.SurfaceWidth,H);
end;

function CaptionAt(const Text: String; Y: Integer): TNewStaticText;
begin
  Result:=TNewStaticText.Create(Home);
  Result.Parent:=Home.Surface;
  Result.Font.Style:=[fsBold];
  Result.Font.Color:=$003C3120;
  Result.Top:=Y;
  Result.Caption:=Text;
end;

procedure AddInventory(const Summary: String; Y,H: Integer);
var Panel: TPanel; List: TNewMemo; Content: String;
begin
  Panel:=BlockPanel(Home.Surface,Y,H,$00F9F7F5);
  List:=TNewMemo.Create(Home);
  List.Parent:=Panel;
  List.SetBounds(ScaleX(12),ScaleY(8),Panel.Width-ScaleX(24),H-ScaleY(16));
  List.ReadOnly:=True;
  List.BorderStyle:=bsNone;
  List.Color:=Panel.Color;
  List.Font.Color:=$005B5043;
  Content:=Summary;
  List.Text:=Content;
  if (List.Lines.Count=2) and (List.Height>=ScaleY(48)) then
  begin
    StringChangeEx(Content,#13#10,#13#10#13#10,True);
    List.Text:=Content;
  end;
  if List.Lines.Count*ScaleY(16)>List.Height then List.ScrollBars:=ssVertical;
  List.TabStop:=False;
end;
function SelectedYear(Y: Integer): Boolean;
begin
  Result:=False;
  if YearBoxes[Y]<>nil then Result:=YearBoxes[Y].Checked;
end;

function IncludesBand(First, Last: Integer): Boolean;
var Y: Integer;
begin
  Result:=True;
  for Y:=First to Last do if SelectedYear(Y) then exit;
  Result:=False;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
var Y: Integer; Saved: String;
begin
  Saved:='';
  for Y:=2020 to 2026 do
    if SelectedYear(Y) then Saved:=Saved+IntToStr(Y)+',';
  SetPreviousData(PreviousDataKey,'CadYears',Saved);
end;

procedure SelectionChanged(Sender: TObject);
var Y, Total, Chosen: Integer;
begin
  Total:=0;
  Chosen:=0;
  for Y:=2020 to 2026 do
  begin
    if Releases[Y]<>'' then Total:=Total+1;
    if SelectedYear(Y) then Chosen:=Chosen+1;
  end;
  CountText.Caption:='已选 '+IntToStr(Chosen)+' / '+IntToStr(Total);
  WizardForm.NextButton.Enabled:=(HostError='') and (Chosen>0) and not Removing;
  if HostError<>'' then Notice.Caption:=HostError
  else if Chosen=0 then Notice.Caption:='请至少勾选一个要安装的 AutoCAD 版本。'
  else Notice.Caption:='安装或卸载前，请保存图纸并退出 AutoCAD 和天正。';
  if (HostError<>'') or (Chosen=0) then Notice.Font.Color:=$002A32AA
  else Notice.Font.Color:=$00796B5F;
end;

procedure ShowHosts;
var Section, Y, I, W, Available, Total, RowSize: Integer; Saved: String; Box: TNewCheckBox;
    Grid: TPanel;
begin
  CaptionAt('AutoCAD 版本',0);
  CountText:=TNewStaticText.Create(Home);
  CountText.Parent:=Home.Surface;
  CountText.AutoSize:=False;
  CountText.Alignment:=taRightJustify;
  CountText.Font.Color:=$006D6800;
  CountText.Font.Style:=[fsBold];
  CountText.SetBounds(Home.SurfaceWidth-ScaleX(95),0,ScaleX(95),ScaleY(20));
  Saved:=GetPreviousData('CadYears','');
  Total:=0;
  for Y:=2020 to 2026 do if Releases[Y]<>'' then Total:=Total+1;
  RowSize:=26;
  if Total>4 then RowSize:=23;
  if AcadSummary<>'' then RowSize:=21;
  Section:=ScaleY(23);
  Grid:=BlockPanel(Home.Surface,Section,ScaleY(12+RowSize*((Total+1) div 2)),$00F6F7ED);
  Grid.Visible:=Total>0;
  W:=(Home.SurfaceWidth-ScaleX(24)) div 2;
  I:=0;
  for Y:=2020 to 2026 do
  begin
    if Releases[Y]='' then continue;
    Box:=TNewCheckBox.Create(Home);
    Box.Parent:=Grid;
    Box.Color:=Grid.Color;
    Box.SetBounds(ScaleX(12)+(I mod 2)*W,ScaleY(6+RowSize*(I div 2)),W,ScaleY(RowSize));
    Box.Caption:='AutoCAD '+IntToStr(Y)+'    ·    R'+Releases[Y];
    Box.Checked:=(Saved='') or (Pos(IntToStr(Y)+',',Saved)>0);
    Box.OnClick:=@SelectionChanged;
    YearBoxes[Y]:=Box;
    I:=I+1;
  end;
  if Total>0 then Section:=Section+Grid.Height;
  if AcadSummary<>'' then
  begin
    AddInventory(AcadSummary,Section+ScaleY(4),ScaleY(36));
    Section:=Section+ScaleY(40);
  end;
  Section:=Section+ScaleY(18);
  CaptionAt('天正环境',Section);
  Section:=Section+ScaleY(23);
  Available:=Home.SurfaceHeight-ScaleY(65);
  AddInventory(TangentSummary,Section,Available-Section-ScaleY(15));
  BlockPanel(Home.Surface,Available,1,$00EBE6DF);
  InstallStatus:=CaptionAt('',Available+ScaleY(12));
  Notice:=TNewStaticText.Create(Home);
  Notice.Parent:=Home.Surface;
  Notice.AutoSize:=False;
  Notice.WordWrap:=True;
  Notice.SetBounds(0,Available+ScaleY(34),Home.SurfaceWidth,ScaleY(31));
end;
