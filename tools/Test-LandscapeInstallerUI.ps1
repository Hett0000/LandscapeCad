#requires -Version 7.0
# Exercise only the private test installer and its own wizard process.
param([string]$PriorBuild,[switch]$UpdatePromptOnly)
$ErrorActionPreference='Stop'
$r=& "$PSScriptRoot/Build-LandscapeInstaller.ps1" -TestBuild
$dir=(Resolve-Path $r.Workspace).Path
"UI test folder $dir"
$id=Split-Path $dir -Leaf
if(!$r.Test -or !$dir.StartsWith((Resolve-Path "$PSScriptRoot/obj/setup").Path+'\') -or $id -notmatch '^[a-f0-9]{32}$'){throw 'Invalid test folder'}
$bundle="$dir\lab\LandscapeCad2023.bundle"
$reg="HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LandscapeCad.Lab.$($id)_is1"
$remove="$bundle\Maintenance\unins000.exe"
$dir
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
public class WizardProbe{
    public IntPtr Handle;
    public string Caption;
    public bool Enabled;
    public string Kind;
    public int ID;
    delegate bool Visitor(IntPtr h,IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor fn,IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h,Visitor fn,IntPtr param);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int id);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h,IntPtr dc,uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h,[Out] int[] rect);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder s,int n);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h,int msg,IntPtr w,StringBuilder s,int flags,int time,out IntPtr n);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    public static void Click(int pid,IntPtr h){
        int owner;
        GetWindowThreadProcessId(h,out owner);
        if(pid!=owner || !IsWindowEnabled(h)) throw new Exception("Unexpected target");
        PostMessage(h,245,IntPtr.Zero,IntPtr.Zero);
    }
    public static WizardProbe[] Scan(int pid){
        var result=new List<WizardProbe>();
        Visitor visit=(h,p)=>{
            int owner;
            GetWindowThreadProcessId(h,out owner);
            if(pid!=owner||!IsWindowVisible(h))return true;
            var s=new StringBuilder(512);
            GetClassName(h,s,512);
            string kind=s.ToString();
            IntPtr n;
            s.Clear();
            SendMessageTimeout(h,13,(IntPtr)512,s,2,300,out n);
            result.Add(new WizardProbe{Handle=h,Caption=s.ToString(),Kind=kind,ID=GetDlgCtrlID(h),Enabled=IsWindowEnabled(h)});
            return true;
        };
        EnumWindows((h,p)=>{int owner;GetWindowThreadProcessId(h,out owner);if(pid==owner && IsWindowVisible(h)){visit(h,p);EnumChildWindows(h,visit,p);}return true;},IntPtr.Zero);
        return result.ToArray();
    }
}
'@
function Wait-LandscapeControl([string]$Pattern,[int]$ButtonId=-1){
    for($i=0;$i -lt 100;$i++){
        $rows=[WizardProbe]::Scan($wizardID)
        $item=$rows|Where-Object { if($ButtonId -ge 0){$_.ID -eq $ButtonId -and $_.Kind -eq 'Button'}else{$_.Caption -match $Pattern -and $_.Enabled} }|Select-Object -First 1
        if($item){return $item}
        Start-Sleep -Milliseconds 180
    }
    $rows|Where-Object Caption |Format-Table Kind,Caption,ID,Enabled|Out-Host
    throw "Control missing $Pattern $ButtonId"
}
function Invoke-LandscapeClick([string]$Pattern,[int]$ButtonId=-1) {
    $c=Wait-LandscapeControl $Pattern $ButtonId
    [WizardProbe]::Click($wizardID,$c.Handle)
    Start-Sleep -Milliseconds 500
}
function Invoke-LabSilent([string]$file){
    $p=Start-Process -FilePath $file -WindowStyle Hidden -WorkingDirectory $dir -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -PassThru
    if(!$p.WaitForExit(35000) -or $p.ExitCode -ne 0){throw "Failed $file"}
}
function Open-LandscapeTestWindow([string]$Mode){
    $script:stub=Start-Process -FilePath $r.Installer -PassThru -WindowStyle Hidden -WorkingDirectory $dir -ArgumentList ("/SP- /$Mode=1 "+'/LOG="'+$dir+'\'+$Mode+'.log"')
    for($i=0;$i -lt 30;$i++){
        $script:child=Get-CimInstance Win32_Process -Filter "ParentProcessId=$($stub.Id)"|Where-Object {$_.Name -like '*.tmp' -and $_.CommandLine.Contains($dir)} |Select-Object -First 1
        if($child){break}
        Start-Sleep -Milliseconds 250
    }
    if(!$child){throw 'Private wizard process not identified'}
    $script:wizardID=[int]$child.ProcessId
}
function Save-LandscapeWizardImage([string]$Name='wizard') {
    Add-Type -AssemblyName System.Drawing
    $form=[WizardProbe]::Scan($wizardID) |Where-Object Kind -eq 'TWizardForm' |Select-Object -First 1
    $rect=[int[]]::new(4)
    if(!$form -or ![WizardProbe]::GetWindowRect($form.Handle,$rect)){return}
    $bitmap=[Drawing.Bitmap]::new(($rect[2]-$rect[0]),($rect[3]-$rect[1]))
    $g=[Drawing.Graphics]::FromImage($bitmap)
    $dc=$g.GetHdc()
    try {$ok=[WizardProbe]::PrintWindow($form.Handle,$dc,2)}
    finally {$g.ReleaseHdc($dc); $g.Dispose()}
    try {if($ok){$bitmap.Save("$dir\$Name.png",[Drawing.Imaging.ImageFormat]::Png)}}
    finally {$bitmap.Dispose()}
}
try{
    $first=$r.Installer
    if($PriorBuild){
        $old=(Resolve-Path -LiteralPath $PriorBuild).Path
        if(!(Split-Path $old -Parent).Equals((Split-Path $dir -Parent)) -or
            !(Select-String -LiteralPath "$old/LandscapeCad.iss" -Pattern '^(AppId=LandscapeCad\.Lab\.\{#LabId\}|  #define InstallId "LandscapeCad\.Lab\." \+ LabId)$' -Quiet)){
            throw 'Expected a prior build supporting isolated test mode'
        }
        $meta=Get-Content -LiteralPath "$old/stage/Contents/Windows/build.json" -Raw|ConvertFrom-Json
        $pc=(Get-FileHash -LiteralPath "$old/stage/Contents/Windows/Plotters/LandscapeCad PDF.pc3").Hash
        $pm=(Get-FileHash -LiteralPath "$old/stage/Contents/Windows/Plotters/PMP Files/LandscapeCad PDF.pmp").Hash
        $priorOut=(New-Item -ItemType Directory -Path "$dir/prior").FullName
        & "$PSScriptRoot/obj/setup/inno/tools/ISCC.exe" /Qp "/DTestRoot=$dir\lab" "/DLabId=$id" "/DOutDir=$priorOut" "/DVersion=$($meta.Version)" "/DStage=$old\stage" "/DDeviceHash=$pc" "/DPaperHash=$pm" "$old/LandscapeCad.iss"
        if($LASTEXITCODE){throw 'Previous installer build failed'}
        $first=(Get-Item "$priorOut/*-Setup.exe").FullName
    }
    if($UpdatePromptOnly){
        Open-LandscapeTestWindow 'FROMCAD'
        [void](Wait-LandscapeControl '保存全部图纸，关闭 AutoCAD 和天正')
        Invoke-LandscapeClick '^确定'
    }else{Open-LandscapeTestWindow 'fresh'}
    [void](Wait-LandscapeControl '^首次安装')
    Save-LandscapeWizardImage 'fresh'
    Invoke-LandscapeClick '^取消'
    Invoke-LandscapeClick '' 6
    if(!$stub.WaitForExit(15000)){throw 'Fresh wizard did not close'}
    if($UpdatePromptOnly){'PASS update prompt, setup opened and cancelled';return}
    Invoke-LabSilent $first
    if(!(Test-Path $reg) -or !(Test-Path $remove)){throw 'Missing test installation'}
    if($PriorBuild){
        Invoke-LabSilent $r.Installer
        $routes=([xml](Get-Content "$bundle/PackageContents.xml" -Raw)).ApplicationPackage.Components
        if(!$routes -or ($routes|Where-Object {!(Test-Path "$bundle/$($_.ComponentEntry[0].ModuleName)") -or $_.RuntimeRequirements.SeriesMin -ne $_.RuntimeRequirements.SeriesMax}) -or
           (Get-ItemProperty -LiteralPath $reg).DisplayVersion -ne ([xml](Get-Content "$dir/stage/PackageContents.xml" -Raw)).ApplicationPackage.AppVersion){
            throw 'Direct upgrade failed'
        }
        Invoke-LabSilent $remove
        for($i=0;$i -lt 60 -and (Test-Path $remove);$i++){Start-Sleep -Milliseconds 200}
        if((Test-Path $reg) -or (Test-Path "$bundle/PackageContents.xml")){throw 'Upgrade removal incomplete'}
        'PASS direct upgrade and removal'
        Invoke-LabSilent $first
    }
    $v=(Get-ItemProperty -LiteralPath $reg).DisplayVersion
    Open-LandscapeTestWindow 'LabNoTarget'
    [void](Wait-LandscapeControl '^未检测到可用的 AutoCAD')
    Save-LandscapeWizardImage 'missing'
    [void](Wait-LandscapeControl '^卸载已安装版本')
    $next=[WizardProbe]::Scan($wizardID) | Where-Object Caption -Match '^更新或修复'
    if(!$next -or $next.Enabled){throw 'Missing CAD must block install'}
    Invoke-LandscapeClick '^关闭'
    if(!$stub.WaitForExit(15000)){throw 'Wizard did not close'}
    'PASS missing target allows removal only'
    Open-LandscapeTestWindow 'LabNoTangent'
    [void](Wait-LandscapeControl '^未检测到天正')
    [void](Wait-LandscapeControl '^更新或修复')
    Invoke-LandscapeClick '^取消'
    Invoke-LandscapeClick '' 6
    if(!$stub.WaitForExit(15000)){throw 'Wizard did not close'}
    'PASS optional Tangent'
    Open-LandscapeTestWindow 'wizard'
    [void](Wait-LandscapeControl ('已安装.*LandscapeCad '+[regex]::Escape($v)))
    [void](Wait-LandscapeControl '^更新或修复')
    $hostsFound=& "$PSScriptRoot/Get-LandscapeHosts.ps1" -Json | ConvertFrom-Json
    $rows=[WizardProbe]::Scan($wizardID) | Where-Object { $_.Kind -eq 'TNewMemo' -or $_.Caption -match '^AutoCAD 202[0-6] +· +R' }
    Save-LandscapeWizardImage
    $inventory=$rows.Caption -join [Environment]::NewLine
    $inventory
    foreach($hostInfo in $hostsFound.AutoCAD){
        if($inventory -notmatch "AutoCAD $($hostInfo.Year) .*R$([regex]::Escape($hostInfo.Release))\b"){throw 'AutoCAD missing'}
    }
    $choices=[regex]::Matches($inventory,'AutoCAD (202[0-6]) +· +R(\d+\.\d+)')
    $count=$choices.Count
    if(!$count){throw 'Missing installation targets'}
    $catalog=([xml](Get-Content "$PSScriptRoot/../src/Compatibility/Hosts.xml" -Raw)).Hosts
    foreach($core in $hostsFound.Tangent | Where-Object { $_.Core -eq 'sys24x64' -and $_.KnownKernel }){
        $name=($catalog.Tangent | Where-Object sha256 -eq $core.SHA256).name
        if([regex]::Matches($inventory,[regex]::Escape($name)+' .*R24 核心匹配').Count -ne 1){throw "Invalid inventory for $name"}
    }
    'PASS detected hosts'
    "PASS installed version $v"
    Invoke-LandscapeClick '^卸载已安装版本'
    Invoke-LandscapeClick '' 7
    if(!(Test-Path $remove)){throw 'Cancel removed files'}
    'PASS cancelled'
    Invoke-LandscapeClick '^卸载已安装版本'
    Invoke-LandscapeClick '' 6
    [void](Wait-LandscapeControl '^继续安装')
    Save-LandscapeWizardImage 'removed'
    if((Test-Path $reg) -or (Test-Path $remove)){throw 'Removal not complete'}
    'PASS removed in wizard'
    foreach($choice in $choices){Invoke-LandscapeClick ('^AutoCAD '+$choice.Groups[1].Value+' ')}
    [void](Wait-LandscapeControl '^请至少勾选')
    if(([WizardProbe]::Scan($wizardID) | Where-Object Caption -Match '^继续安装').Enabled){throw 'Empty selection allowed'}
    'PASS empty selection blocked'
    $only=($choices|Sort-Object Value|Select-Object -Last 1)
    $year=$only.Groups[1].Value
    Invoke-LandscapeClick "^AutoCAD $year "
    Invoke-LandscapeClick '^继续安装'
    [void](Wait-LandscapeControl '^安装汇总')
    [void](Wait-LandscapeControl "^安装版本 +AutoCAD $year$")
    'PASS single selection directly to summary'
    Invoke-LandscapeClick '^上一步'
    [void](Wait-LandscapeControl ("^已选 1 / "+$choices.Count+'$'))
    Invoke-LandscapeClick '^继续安装'
    [void](Wait-LandscapeControl '^安装汇总')
    'PASS summary back to version selection and forward'
    Invoke-LandscapeClick '^安装\(&I\)'
    Invoke-LandscapeClick '^完成\(&F\)'
    if(!$stub.WaitForExit(15000) -or !(Test-Path $reg)){throw 'Reinstall failed'}
    $routes=@(([xml](Get-Content "$bundle/PackageContents.xml" -Raw)).ApplicationPackage.Components)
    $series='R'+$only.Groups[2].Value
    if($routes.Count -ne 1 -or $routes[0].RuntimeRequirements.SeriesMin -ne $series -or $routes[0].RuntimeRequirements.SeriesMax -ne $series){throw 'Unexpected autoload version'}
    if(!(Test-Path "$bundle/$($routes[0].ComponentEntry[0].ModuleName)") -or @(Get-ChildItem "$bundle/Contents/*/LandscapeCad.dll").Count -ne 1){throw 'Unselected binaries'}
    foreach($choice in $choices){
        $y=$choice.Groups[1].Value
        $plot="$dir\lab\模拟用户\$y\Plotters"
        if((Test-Path "$plot/LandscapeCad PDF.pc3") -ne ($y -eq $year) -or (Test-Path "$plot/PMP Files/LandscapeCad PDF.pmp") -ne ($y -eq $year)){throw "Incorrect plotter $y"}
    }
    "PASS installed only $year in same wizard"
    Open-LandscapeTestWindow 'LabAllHosts'
    [void](Wait-LandscapeControl '^已选 1 / 7')
    Invoke-LandscapeClick "^AutoCAD $year "
    [void](Wait-LandscapeControl '^请至少勾选')
    'PASS restored previous selection'
    foreach($y in 2021,2023,2025){Invoke-LandscapeClick "^AutoCAD $y "}
    [void](Wait-LandscapeControl '^已选 3 / 7')
    Save-LandscapeWizardImage 'seven'
    Invoke-LandscapeClick '^更新或修复'
    [void](Wait-LandscapeControl '^安装汇总')
    [void](Wait-LandscapeControl '^安装版本 +AutoCAD 2021、2023、2025')
    Save-LandscapeWizardImage 'summary'
    'PASS multiple selections directly to summary'
    Invoke-LandscapeClick '^安装\(&I\)'
    [void](Wait-LandscapeControl '^完成\(&F\)')
    Save-LandscapeWizardImage 'finish'
    [void](Wait-LandscapeControl '^开始绘图')
    Invoke-LandscapeClick '^完成\(&F\)'
    if(!$stub.WaitForExit(15000)){throw 'Change targets failed'}
    $routes=@(([xml](Get-Content "$bundle/PackageContents.xml" -Raw)).ApplicationPackage.Components)
    foreach($bound in 'SeriesMin','SeriesMax'){
        if(($routes.RuntimeRequirements.$bound -join ',') -ne 'R24.0,R24.2,R25.0'){throw "Wrong $bound"}
    }
    'PASS nonconsecutive selections within and across SDK families'
}finally{
    if($stub -and !$stub.HasExited -and $wizardID){
        $proc=Get-Process -Id $wizardID -ErrorAction SilentlyContinue
        if($proc -and $proc.Path -eq $child.ExecutablePath){$proc.Kill();[void]$proc.WaitForExit(3000)}
    }
    if((Test-Path $remove) -and (Test-Path $reg)){Invoke-LabSilent $remove}
}
