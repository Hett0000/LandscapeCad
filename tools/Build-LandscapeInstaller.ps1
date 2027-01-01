#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Package,
    [string]$Compiler,
    [switch]$TestBuild
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$cache="$PSScriptRoot/obj/setup"
if(!$Compiler){$Compiler="$cache/inno/tools/ISCC.exe"}
if(!(Test-Path -LiteralPath $Compiler)){
    $archive="$cache/tools.innosetup.6.7.3.nupkg"
    [void][IO.Directory]::CreateDirectory($cache)
    if(!(Test-Path $archive)){
        Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' -OutFile $archive
    }
    if((Get-FileHash -LiteralPath $archive).Hash -ne 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'){throw 'Unexpected compiler package'}
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,"$cache/inno")
}
$version=([xml](Get-Content "$root/src/LandscapeCad/LandscapeCad.csproj" -Raw)).Project.PropertyGroup.Version
if(!$Package){$Package="$root/dist/LandscapeCad-$version-AutoCAD2020-2026"}
$Package=(Resolve-Path -LiteralPath $Package).Path
$meta=Get-Content -LiteralPath "$Package/build.json" -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
if($meta.AutoCAD -ne '2020-2026' -or $meta.Version -ne $version){throw 'Requires matching multi-version release'}
$tag=[guid]::NewGuid().ToString('N')
$work=[IO.Path]::GetFullPath("$cache/$tag")
$stage=Join-Path $work 'stage'
$dest="$stage/Contents/Windows"
[void][IO.Directory]::CreateDirectory($dest)
foreach($pair in $meta.SHA256.GetEnumerator()){
    $path=[IO.Path]::GetFullPath((Join-Path $Package $pair.Key))
    if(!$path.StartsWith(($Package+'\'),[StringComparison]::OrdinalIgnoreCase) -or (Get-FileHash -LiteralPath $path).Hash -ne $pair.Value){throw "Invalid payload $path"}
    $target=Join-Path "$stage/Contents" $pair.Key
    [void][IO.Directory]::CreateDirectory((Split-Path $target))
    Copy-Item -LiteralPath $path -Destination $target
}
foreach($folder in 'R23','Windows','R25'){
    $ime=@{R23='2020';Windows='2021-2024';R25='2025-2026'}[$folder]
    foreach($file in 'LandscapeCad.dll','H2C/tools.lsp','H2C/SvgImport.dll','H2C/H2Slope.dll',"H2C/CAD_AutoIME_$ime.dll"){
        if(!(Test-Path -LiteralPath "$stage/Contents/$folder/$file")){throw "Missing $folder $file"}
    }
    if([Reflection.AssemblyName]::GetAssemblyName("$stage/Contents/$folder/LandscapeCad.dll").Version.ToString(3) -ne $version){throw 'DLL version mismatch'}
}
if(!$meta.PublicRelease){
    Copy-Item -Path "$Package/Windows/*.png","$Package/Windows/*.xlsx","$Package/Windows/示例" -Destination $dest -Recurse
}
Copy-Item -LiteralPath "$Package/Windows/licenses","$Package/Windows/Plotters","$Package/build.json","$root/LICENSE","$root/THIRD_PARTY_NOTICES.md" -Destination $dest -Recurse
Copy-Item -LiteralPath "$root/src/LandscapeCad/README.md" -Destination $dest
Get-Content "$root/installer/使用说明.txt" -Raw -Encoding utf8 | Set-Content -LiteralPath "$dest/使用说明.txt" -Encoding utf8BOM
$manifest=(Get-Content "$root/installer/PackageContents.xml" -Raw -Encoding utf8).Replace('@VERSION@',$version)
foreach($entry in ([xml]$manifest).ApplicationPackage.Components.ComponentEntry){
    if(!(Test-Path -LiteralPath "$stage/$($entry.ModuleName)")){throw 'Invalid bundle path'}
}
[IO.File]::WriteAllText("$stage/PackageContents.xml",$manifest)
$device=(Get-FileHash -LiteralPath "$dest/Plotters/LandscapeCad PDF.pc3").Hash
$paper=(Get-FileHash -LiteralPath "$dest/Plotters/PMP Files/LandscapeCad PDF.pmp").Hash
if($device -ne '095D66BF1DBFAD40B5CD8F705C1947240E2489A91DD6C91376702F7B7606FFBF' -or
   $paper -ne '1C02CD1A2B7FBC89BBABA56B01112505A28459CDF63DA13373467D3CD3095908'){throw 'Review changed plotter profiles before distributing'}
foreach($script in 'LandscapeCad.iss','Messages.iss','HostDetection.iss'){
    Get-Content -LiteralPath "$root/installer/$script" -Encoding utf8 -Raw | Set-Content -LiteralPath "$work/$script" -Encoding utf8BOM
}
# Share the runtime's release map and exact kernel fingerprints with the offline wizard.
$catalog=([xml](Get-Content "$root/src/Compatibility/Hosts.xml" -Raw -Encoding utf8)).Hosts
$lookup=@(
    '#ifdef TestRoot'
    'procedure SimulateAllHosts;'
    'begin'
    '  TargetFound:=True;'
    foreach($cad in $catalog.AutoCAD){ "  Releases[$($cad.year)]:='$($cad.release)';" }
    'end;'
    '#endif'
    'function AcadYear(const Release: String): String;'
    'begin'
    "  Result:='';"
    foreach($cad in $catalog.AutoCAD){
        if($cad.release -notmatch '^\d+\.\d+$' -or $cad.year -notmatch '^\d{4}$'){throw 'Invalid AutoCAD catalog entry'}
        "  if Release='$($cad.release)' then Result:='$($cad.year)';"
    }
    'end;'
    'function TangentVersion(const Major, Digest: String): String;'
    'begin'
    "  Result:='';"
    foreach($core in $catalog.Tangent){
        if($core.sha256 -notmatch '^[A-F0-9]{64}$' -or $core.major -notmatch '^\d+$'){throw 'Invalid Tangent catalog entry'}
        "  if (Major='$($core.major)') and (CompareText(Digest,'$($core.sha256)')=0) then Result:='$($core.name.Replace("'","''"))';"
    }
    'end;'
)
$lookup | Set-Content -LiteralPath "$work/HostCatalog.iss" -Encoding utf8BOM
# Select exact releases even when several years share the same binary.
$bundle=([xml]$manifest).ApplicationPackage
$header=$bundle.CloneNode($true)
foreach($node in @($header.Components)){[void]$header.RemoveChild($node)}
$start=$header.OuterXml.Replace('</ApplicationPackage>','').Replace("'","''")
$builder=@(
    'function SelectedManifest: String;'
    'begin'
    "  Result:='$start';"
    foreach($cad in $catalog.AutoCAD){
        $series='R'+$cad.release
        $match=@($bundle.Components | Where-Object {$_.RuntimeRequirements.SeriesMin -le $series -and $_.RuntimeRequirements.SeriesMax -ge $series})
        if($match.Count -ne 1){throw "Missing or ambiguous route $series"}
        $node=$match[0].CloneNode($true)
        $node.RuntimeRequirements.SeriesMin=$series
        $node.RuntimeRequirements.SeriesMax=$series
        $main=$node.SelectSingleNode('ComponentEntry[@AppType=".Net"]')
        $main.AppName="LandscapeCad$($cad.year)"
        $node.SelectSingleNode('ComponentEntry[contains(@ModuleName,"CAD_AutoIME_")]').AppName="LandscapeCad.AutoIME$($cad.year)"
        if($main.Commands){$main.Commands.GroupName="LandscapeCad$($cad.year)"}
        $node.SelectSingleNode('ComponentEntry[contains(@ModuleName,".cuix")]').AppName="LandscapeCad.AttributeEditor$($cad.year)"
        $fragment=$node.OuterXml.Replace("'","''")
        "  if SelectedYear($($cad.year)) then Result:=Result+#13#10+'$fragment';"
    }
    "  Result:=Result+#13#10+'</ApplicationPackage>';"
    'end;'
)
$builder | Set-Content -LiteralPath "$work/Manifest.iss" -Encoding utf8BOM
$plotters=foreach($y in 2020..2026){
    foreach($i in 0,1){
        $item=@('{#Device}','PMP Files\{#Paper}')[$i]
        'Source: "{#Stage}\Contents\Windows\Plotters\'+$item+'"; DestDir: "{code:PlotDir|'+$y+$i+'}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NewPlotFile('+$y+','+$i+'); AfterInstall: Remember('+$y+','+$i+')'
    }
}
$plotters|Set-Content "$work/Plotters.iss" -Encoding utf8BOM
$out="$root/dist/LandscapeCad-$version-AutoCAD2020-2026-Installer"
$opts=@('/Qp',"/DVersion=$version","/DStage=$stage","/DDeviceHash=$device","/DPaperHash=$paper")
if($TestBuild){
    $out=$work
    $opts+=@("/DTestRoot=$work\lab","/DLabId=$tag")
}
[void][IO.Directory]::CreateDirectory($out)
& $Compiler @opts "/DOutDir=$out" "$work/LandscapeCad.iss" | Out-Host
if($LASTEXITCODE){throw 'ISCC failed'}
$exe=(Get-Item -LiteralPath "$out/LandscapeCad-$version-AutoCAD2020-2026-Setup.exe").FullName
[pscustomobject]@{Installer=$exe;SHA256=(Get-FileHash -LiteralPath $exe).Hash;Workspace=$work;Test=$TestBuild}
