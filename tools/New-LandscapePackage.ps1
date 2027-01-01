#requires -Version 7.0
# Release from a tested bin folder. Never copy plug-in binaries from the asset source.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AssetDirectory,
    [Parameter(Mandatory)][string[]]$TestDirectory,
    [int]$AutoCADYear=2023,
    [string]$AutoCADInstallDir
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/CadHost.ps1"
$target=Resolve-LandscapeBuildTarget $AutoCADYear $AutoCADInstallDir
$root=Split-Path $PSScriptRoot
$source="$root/src/LandscapeCad"
$bin=(Resolve-Path "$source/$($target.Output)").Path
$assets=(Resolve-Path -LiteralPath $AssetDirectory).Path
$main="$bin/LandscapeCad.dll"
$assembly=[Reflection.Assembly]::LoadFile($main)
$version=$assembly.GetName().Version.ToString(3)
$expected=([xml](Get-Content "$source/LandscapeCad.csproj" -Raw)).Project.PropertyGroup.Version
if ($version -ne $expected) {throw "Rebuild before publishing $expected"}
foreach($id in 'acdbmgd','accoremgd','acmgd','acdbmgdbrep'){
    $ref=$assembly.GetReferencedAssemblies()|Where-Object Name -eq $id
    if (!$ref -or $ref.Version.ToString(2) -ne $target.Release) {throw "Wrong release for $id"}
}
$files=@('LandscapeCad.dll')+@(Get-Content "$PSScriptRoot/LandscapeCad-libs.sha256" | ForEach-Object {($_ -split '\s+')[1]})
$files+=@('H2C/H2Slope.dll','H2C/CAD_AutoIME_2021-2024.dll')
if ($AutoCADYear -ge 2023) { $files+='H2C/SvgImport.dll' }
$files+=@(Get-ChildItem "$source/H2C/*.lsp" |ForEach-Object {"H2C/$($_.Name)"})
$files+=@(Get-ChildItem "$root/Data/Dwg/LinePattern/Standard/*.dwg" |ForEach-Object {"Data/Dwg/LinePattern/Standard/$($_.Name)"})
foreach($test in $TestDirectory){
    $log=Join-Path $test 'console.log'
    if(!(Select-String -LiteralPath $log -Encoding Unicode -SimpleMatch "AutoCAD $AutoCADYear  R$($target.Release)" -Quiet)){
        throw "Wrong test host in $log"
    }
    $report=Join-Path $test 'report.txt'
    $smoke=Join-Path $test 'landscape-smoke-result.txt'
    $markers=Get-Content $log -Encoding Unicode
    $h2c=@('modules','layer','layercontrol','lock','undo','block','slope','audit','ime')
    if($AutoCADYear -ge 2023){$h2c+=@('svgpicker','svg')}
    $missing=@($h2c|Where-Object {$markers -notcontains "H2C_PASS $_"})
    if(!(((Test-Path $report) -and (Get-Content $report -Tail 1) -eq 'Done') -or
        ((Test-Path $smoke) -and (Get-Content $smoke -Raw).StartsWith('PASS:')) -or
        $missing.Count -eq 0)){
        throw "Missing test completion in $test"
    }
}
$hashes=[ordered]@{}
foreach($name in $files){
    $hash=(Get-FileHash -LiteralPath "$bin/$name").Hash
    foreach($test in $TestDirectory){
        if((Get-FileHash -LiteralPath "$test/$name").Hash -ne $hash){throw "Test mismatch $test/$name"}
    }
    $hashes[$name]=$hash
}
$out=(New-Item -ItemType Directory -Path "$root/dist/LandscapeCad-$version-AutoCAD$AutoCADYear").FullName
foreach($name in $files){
    $path=Join-Path $out $name
    [void][IO.Directory]::CreateDirectory((Split-Path $path))
    Copy-Item -LiteralPath "$bin/$name" -Destination $path
    if((Get-FileHash -LiteralPath $path).Hash -ne $hashes[$name]){throw "Copy mismatch $name"}
}
Copy-Item -Path "$assets/*.png","$assets/*.xlsx","$assets/示例","$assets/licenses","$source/README.md" -Destination $out -Recurse
if ((Split-Path $assets -Leaf) -like "*-AutoCAD$AutoCADYear" -and (Test-Path "$assets/Plotters")) {
    Copy-Item -LiteralPath "$assets/Plotters" -Destination $out -Recurse
}
[ordered]@{Version=$version;AutoCAD=$AutoCADYear;Release=$target.Release;Runtime=$target.Runtime;SHA256=$hashes} |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$out/build.json" -Encoding utf8
Write-Output "$out/LandscapeCad.dll"
