#requires -Version 7.0
param([string]$AssetDirectory="$PSScriptRoot/../dist/LandscapeCad-0.6.34-AutoCAD2023",
      [switch]$FrameRecognitionOnly,
      [switch]$IndexReviewOnly,
      [switch]$IndexStyleOnly,
      [switch]$ProjectSelectionOnly,
      [switch]$LayerControlOnly,
      [switch]$PrintRefreshOnly,
      [switch]$DirectoryEditOnly,
      [switch]$IndexEditorOnly,
      [switch]$GuideAlignmentOnly,
      [switch]$AttributeHolesOnly,
      [switch]$BlockTextOnly,
      [switch]$MenuOrderOnly,
      [switch]$LayoutMaterialOnly,
      [switch]$MaterialLibraryOnly,
      [switch]$PavingProjectOnly,
      [switch]$AttributeSidebarOnly,
      [switch]$PublicRelease,
      [string]$Results="$PSScriptRoot/obj")
$ErrorActionPreference='Stop'
. "$PSScriptRoot/CadHost.ps1"
$root=Split-Path $PSScriptRoot
$version=([xml](Get-Content "$root/src/LandscapeCad/LandscapeCad.csproj" -Raw)).Project.PropertyGroup.Version
$bands=[ordered]@{'2020'='R23';'2023'='Windows';'2026'='R25'}
$dest="$root/dist/LandscapeCad-$version-AutoCAD2020-2026"
if(!$PublicRelease -and (!(Test-Path -LiteralPath "$root/Data/Dwg/LinePattern/Standard") -or
    !(Get-ChildItem -LiteralPath "$root/Data/Dwg/LinePattern/Standard" -File -Filter '*.dwg'))){
    throw 'Full releases require the authorized DWG line pattern library. See docs/开发与发布.md.'
}
$assets=(Resolve-Path -LiteralPath $AssetDirectory).Path
$work=(New-Item -ItemType Directory -Path "$PSScriptRoot/obj/packages/$([guid]::NewGuid().ToString('N'))").FullName
$map=[ordered]@{}
$suites=if($MenuOrderOnly){'MenuOrder'}elseif($BlockTextOnly){'BlockText'}elseif($AttributeSidebarOnly){'AttributeSidebar'}elseif($AttributeHolesOnly){'AttributeHoles'}elseif($FrameRecognitionOnly){'FrameRecognition'}else{'Smoke','Grid','H2C','Sheets'}
if($LayoutMaterialOnly){$suites=@('MenuOrder','LayoutMaterial')}
if($MaterialLibraryOnly){$suites=@('LayoutMaterial')}
if($IndexReviewOnly){$suites=@('IndexReview')}
if($IndexStyleOnly){
    $suites=@('IndexStyle','MenuOrder')
    if($AttributeSidebarOnly){$suites+='AttributeSidebar'}
}
if($ProjectSelectionOnly){$suites=@('ProjectSelection')}
if($LayerControlOnly){$suites=@('LayerControl')}
if($DirectoryEditOnly){$suites=if($IndexStyleOnly){$suites+'DirectoryEdit'}else{'DirectoryEdit'}}
if($PrintRefreshOnly){$suites=@('PrintRefresh')}
if($IndexEditorOnly){$suites=@('IndexStyle','LayoutMaterial','BlockText')}
if($GuideAlignmentOnly){$suites=@('GuideAlignment','IndexStyle','LayoutMaterial')}
if($PavingProjectOnly){$suites=@('WaterHoles','PavingLayout','FrameRecognition')}
foreach($year in $bands.Keys){
    $band=Get-LandscapeBand $year
    $src=(Resolve-Path "$root/src/LandscapeCad/$($band.Output)").Path
    $folder=$bands[$year]
    $ime=@{'2020'='2020';'2023'='2021-2024';'2026'='2025-2026'}[$year]
    $files=@('LandscapeCad.dll','H2C/H2Slope.dll','H2C/SvgImport.dll',"H2C/CAD_AutoIME_$ime.dll")
    foreach($dll in $files){
        $a=[Reflection.Assembly]::LoadFile("$src\$dll")
        if($dll -eq 'LandscapeCad.dll' -and $a.GetName().Version.ToString(3) -ne $version){throw "Stale DLL $year"}
        $refs=@($a.GetReferencedAssemblies()|Where-Object Name -in @('acmgd','acdbmgd','accoremgd','acdbmgdbrep'))
        if(!$refs.Count -or ($refs|Where-Object {$_.Version.ToString(2) -ne $band.Release})){throw "Bad API $year $dll"}
    }
    foreach($line in Get-Content "$PSScriptRoot/LandscapeCad-libs.sha256"){
        $hash,$name=$line -split '\s+'
        if($year -eq '2026' -and $name -like 'System.*'){continue}
        if((Get-FileHash "$src/$name").Hash -ne $hash){throw "Bad library $name"}
        $files+=$name
    }
    $files+=@(Get-ChildItem "$root/src/LandscapeCad/H2C/*.lsp" | ForEach-Object {"H2C/$($_.Name)"})
    if(!$PublicRelease){$files+=@(Get-ChildItem "$root/Data/Dwg/LinePattern/Standard/*.dwg"|ForEach-Object {"Data/Dwg/LinePattern/Standard/$($_.Name)"})}
    $runs=@()
    if($year -ne '2020'){
        foreach($suite in $suites){
            $last=Get-Content "$Results/result-$year-$suite.txt" -Tail 1
            if($last -notmatch '^Artifacts: (.+)$'){throw "No passing $year $suite test"}
            $run=$Matches[1]
            if($suite -eq 'AttributeSidebar' -and !(Select-String -LiteralPath "$run/report.txt" -SimpleMatch 'PASS update checks, package integrity and settings' -Quiet)){throw "Missing update checks $year"}
            if($PrintRefreshOnly){
                foreach($check in 'printer preferences','cached drawing','one rescan','updated PDF','missing frame isolated','retry refresh','live open DWG refresh'){
                    if(!(Select-String -LiteralPath "$run/report.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $check for $year"}
                }
            }
            if($suite -eq 'DirectoryEdit'){
                foreach($check in 'directory on layer zero','directory cell copy','directory partial copy','directory preserves format','directory pagination','directory DWG reopen'){
                    if(!(Select-String -LiteralPath "$run/report.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $check for $year"}
                }
            }
            if($LayerControlOnly){
                $log=Get-Content "$run/console.log" -Encoding Unicode
                foreach($check in 'nested_zero','nested_named','nested_undo','outer_layer','all_zero','inherited_isolate','inherited_lisp','layer_timing'){
                    if($log -notcontains "H2C_PASS $check"){throw "Missing $check for $year"}
                }
            }
            if($ProjectSelectionOnly){
                foreach($check in 'DWG modifier clicks','date targets without numbers','IME startup'){
                    if(!(Select-String -LiteralPath "$run/tree.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $check for $year"}
                }
            }
            if($IndexEditorOnly -and $suite -eq 'IndexStyle' -and $year -eq '2023'){$indexSettingsProbe=$run}
            if(($AttributeHolesOnly -or $AttributeSidebarOnly -or $BlockTextOnly) -and $suite -in 'AttributeHoles','AttributeSidebar','BlockText' -and $year -eq '2023'){$settingsProbe=$run}
            if($BlockTextOnly -and !(Select-String -LiteralPath "$run/report.txt" -SimpleMatch 'PASS shared block text' -Quiet)){throw "Missing block text checks $year"}
            if($suite -eq 'AttributeSidebar'){
                foreach($check in 'attribute and sidebar','IME settings','drawing settings tabs and style repair return','settings icons','inline updates'){
                    if(!(Select-String -LiteralPath "$run/report.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $check $year"}
                }
            }
            if($AttributeHolesOnly -and !(Select-String -LiteralPath "$run/report.txt" -SimpleMatch 'PASS attribute settings and hatch cuts' -Quiet)){throw "Missing attribute and hatch checks $year"}
            if($FrameRecognitionOnly -and !(Select-String -LiteralPath "$run/tree.txt" -SimpleMatch 'PASS frame recognition refresh' -Quiet)){throw "Missing frame checks $year"}
            if($IndexReviewOnly){
                foreach($check in 'review red','Shift vertical plus peer row','F8 horizontal from original elbow','native ortho shape 4 corner 3','mask priority'){
                    if(!(Select-String -LiteralPath "$run/tree.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $check for $year"}
                }
            }
            if($suite -eq 'GuideAlignment'){
                foreach($check in 'material to material','material diagonal','index to material','section grips','visible neighbours','paper alignment'){
                    if(!(Select-String -LiteralPath "$run/report.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $check for $year"}
                }
            }
            if($IndexEditorOnly){
                $checks=@{IndexStyle=@('index defaults and overrides','pickbox fallback at outer ring stroke','long sheet number fit and overflow');
                          LayoutMaterial=@('layout material pickbox');BlockText=@('shared block text')}
                foreach($check in $checks[$suite]){
                    if(!(Select-String -LiteralPath "$run/report.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $check for $year"}
                }
            }
            if($suite -eq 'IndexStyle'){
                foreach($check in 'style inspection and dialogs are read-only','create only required dimension style','preserve same-name user overrides',
                    'repair in place and preserve unselected style','style rollback','TCH styles survive DWG reopen','index uses separate Tianzheng note and number styles'){
                    if(!(Select-String -LiteralPath "$run/report.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing style test $check for $year"}
                }
                foreach($check in 'index dot','elevation cap','section preview','visible third point','offscreen guide suppressed','dialog 3 edit','Tianzheng section layer','retired roles removed'){
                    if(!(Select-String -LiteralPath "$run/report.txt" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $check for $year"}
                }
            }
            if($PavingProjectOnly){
                $check=@{WaterHoles='water drawing patch';PavingLayout='layout paving tools';FrameRecognition='print grid excludes masked DWG'}[$suite]
                $report=if($suite -eq 'FrameRecognition'){'tree.txt'}else{'report.txt'}
                if(!(Select-String -LiteralPath "$run/$report" -SimpleMatch "PASS $check" -Quiet)){throw "Missing $suite checks $year"}
            }
            if($suite -eq 'MenuOrder' -and !(Select-String -LiteralPath "$run/report.txt" -SimpleMatch 'PASS sidebar order' -Quiet)){throw "Missing menu order checks $year"}
            if($MaterialLibraryOnly -and !(Select-String -LiteralPath "$run/report.txt" -SimpleMatch 'PASS material library hints, ACI, Excel and picker' -Quiet)){throw "Missing material library checks $year"}
            if($suite -eq 'LayoutMaterial' -and !(Select-String -LiteralPath "$run/report.txt" -SimpleMatch 'PASS second layout and active viewport' -Quiet)){throw "Missing layout material checks $year"}
            if($year -eq '2023' -and $suite -in 'Grid','MenuOrder'){$menuProbe=$run}
            if(!(Select-String -LiteralPath "$run/console.log" -Encoding Unicode -SimpleMatch "AutoCAD $year  R" -Quiet)){throw "Wrong host $run"}
            $runs+=$run
        }
    }
    foreach($file in $files){
        $hash=(Get-FileHash -LiteralPath "$src/$file").Hash
        foreach($test in $runs){
            if((Get-FileHash -LiteralPath "$test/$file").Hash -ne $hash){throw "Test mismatch $test/$file"}
        }
        $path="$work/$folder/$file"
        [void][IO.Directory]::CreateDirectory((Split-Path $path))
        Copy-Item -LiteralPath "$src/$file" -Destination $path
        $map["$folder/$file"]=$hash
    }
    Write-Host "$folder R$($band.Release) $($files.Count) files $($runs.Count) host suites"
}
if($PublicRelease){
    Copy-Item -LiteralPath "$PSScriptRoot/lib/net48/licenses" -Destination "$work/Windows" -Recurse
    foreach($profile in 'LandscapeCad PDF.pc3','PMP Files/LandscapeCad PDF.pmp'){
        $target="$work/Windows/Plotters/$profile"
        [void][IO.Directory]::CreateDirectory((Split-Path $target))
        Copy-Item -LiteralPath "$assets/Plotters/$profile" -Destination $target
    }
    $menuProbe=$settingsProbe=$indexSettingsProbe=$null
}else{
    Copy-Item -Path "$assets/*.png","$assets/*.xlsx","$assets/示例","$assets/licenses","$assets/Plotters" -Destination "$work/Windows" -Recurse
}
Copy-Item -LiteralPath "$root/src/LandscapeCad/README.md" -Destination $work
if($indexSettingsProbe){Copy-Item -LiteralPath "$indexSettingsProbe/index-settings.png" -Destination "$work/Windows/绘图设置.png" -Force}
if($settingsProbe){
    Copy-Item -LiteralPath "$settingsProbe/attribute-settings.png" -Destination "$work/Windows/系统设置-文字编辑.png" -Force
    Copy-Item -LiteralPath "$settingsProbe/settings-shortcuts.png" -Destination "$work/Windows/系统设置-H2C快捷键.png" -Force
    Copy-Item -LiteralPath "$settingsProbe/settings-updates.png" -Destination "$work/Windows/系统设置-版本与更新.png" -Force
    if($AttributeSidebarOnly){
        Copy-Item -LiteralPath "$settingsProbe/settings-ime.png" -Destination "$work/Windows/系统设置-输入法.png" -Force
        Copy-Item -LiteralPath "$settingsProbe/drawing-paper.png" -Destination "$work/Windows/绘图设置.png" -Force
        Copy-Item -LiteralPath "$settingsProbe/drawing-labels.png" -Destination "$work/Windows/绘图设置-标注与线型.png" -Force
    }
}
$ui='Windows/AttributeInPlaceEditor.cuix'
[IO.Compression.ZipFile]::CreateFromDirectory("$root/src/LandscapeCad/AttributeInPlaceEditor/cui-src","$work/$ui")
$map[$ui]=(Get-FileHash -LiteralPath "$work/$ui").Hash
# Include a portable overview of the actual menu controls, outside the installed payload.
if($menuProbe){
$views=foreach($section in '设置','乔木灌木','灌木地被','景观图库','铺装填充','工具','管理出图'){
    $png=[Convert]::ToBase64String([IO.File]::ReadAllBytes("$menuProbe/sidebar-$section.png"))
    "<figure><figcaption>$section</figcaption><img src='data:image/png;base64,$png' alt='$section 展开效果'></figure>"
}
@"
<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>景观主菜单 · $version</title>
<style>
body{margin:32px auto;padding:0 20px;max-width:940px;font:14px 'Microsoft YaHei UI',sans-serif;background:#edf1f5;color:black}
h1{margin:0;font-size:22px}p{margin:8px 0 24px}
main{display:flex;flex-wrap:wrap;gap:18px}figure{margin:0;box-shadow:0 2px 6px #17304b15;border:1px solid #d4dce4}
figcaption{background:#dce4ea;padding:6px 9px;font-size:12px}img{display:block}
</style><h1>景观主菜单 · $version</h1>
<p>七个栏目分别展开的效果。图像来自 AutoCAD 2023 核心控制台中的离屏渲染，菜单宽 115 像素。</p>
<main>$($views -join [Environment]::NewLine)</main></html>
"@ | Set-Content -LiteralPath "$work/主菜单预览.html" -Encoding utf8
}
[ordered]@{Version=$version;AutoCAD='2020-2026';PublicRelease=[bool]$PublicRelease;Tested=@(2023,2026);Suites=@($suites);SHA256=$map} | ConvertTo-Json -Depth 5 | Set-Content "$work/build.json" -Encoding utf8
$null=New-Item -ItemType Directory -Path $dest
Copy-Item "$work/*" -Destination $dest -Recurse
$dest
