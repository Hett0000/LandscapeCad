#requires -Version 7.0
# Offline AutoCAD 2020-2026 build. -SdkBand uses the oldest supported SDK per family.
param(
    [string]$AutoCADInstallDir,
    [switch]$WithTests,
    [switch]$ProbeOnly,
    [switch]$ToolsOnly,
    [switch]$SdkBand,
    [int]$AutoCADYear=2023
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
. "$PSScriptRoot/CadHost.ps1"
$target=if($SdkBand){Get-LandscapeBand $AutoCADYear}else{Resolve-LandscapeBuildTarget $AutoCADYear $AutoCADInstallDir}
$AutoCADInstallDir=$target.Directory
$slot=$target.Slot
$shared="$root/src/Compatibility"
$sharedFiles=@("$shared/HostCatalog.cs","$shared/TangentKernel.cs","$shared/TangentTextStyles.cs")
$resources=@('/resource:"'+$shared+'/Hosts.xml",LandscapeCad.Hosts.xml')
Write-Host "AutoCAD $AutoCADYear R$($target.Release) $($target.Runtime) $AutoCADInstallDir"
$source = Join-Path $root 'src/LandscapeCad'
$output = "$source/$($target.Output)"
$modules = "$root/src/H2C"
$cache = "$modules/obj/offline"
$archive = "$root/Add_Tools/H2Slope-Dev-0.7.8-Offline.zip"
$null = New-Item -ItemType Directory -Force -Path $cache,"$output/H2C"

# Restore pinned SDKs and reference packs, never ship the CAD assemblies.
$zip = $null
try {
    foreach ($line in Get-Content "$PSScriptRoot/H2C-packages.sha256") {
        $hash,$name = $line -split '\s+'
        $folder = Join-Path $cache ([IO.Path]::GetFileNameWithoutExtension($name))
        $package = "$cache/$name"
        if (!(Test-Path $package) -or (Get-FileHash $package).Hash -ne $hash) {
            if(!$zip){
                if(!(Test-Path -LiteralPath $archive)){throw "Missing $name. Run ./tools/Restore-LandscapeDependencies.ps1 first."}
                $zip=[IO.Compression.ZipFile]::OpenRead($archive)
            }
            $entry = $zip.GetEntry("H2Slope-Dev-0.7.8/packages/$name")
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$package,$true)
            if ((Get-FileHash $package).Hash -ne $hash) { throw "Invalid package $name" }
        }
        if (!(Test-Path "$folder/$hash.ready")) {
            [IO.Compression.ZipFile]::ExtractToDirectory($package,$folder,$true)
            New-Item -ItemType File -Path "$folder/$hash.ready" -Force | Out-Null
        }
    }
} finally { if($zip){$zip.Dispose()} }

$csc = "$cache/microsoft.net.compilers.toolset.4.14.0/tasks/net472/csc.exe"
$fx = "$cache/microsoft.netframework.referenceassemblies.net48.1.0.3/build/.NETFramework/v4.8"
$modern=$AutoCADYear -ge 2025
$sdk=(Get-LandscapeBand $AutoCADYear).Release
$pack=if($modern){'net8.0'}else{'net47'}
$uiVersion=if($modern){'25.0.1'}else{"$sdk.0"}
$api = @("$cache/autocad.net.$uiVersion/lib/$pack/AcMgd.dll",
         "$cache/autocad.net.core.$sdk.0/lib/$pack/AcCoreMgd.dll",
         "$cache/autocad.net.model.$sdk.0/lib/$pack/AcDbMgd.dll")
$imeDefine=if($modern){'ACAD2025_2026'}elseif($AutoCADYear -eq 2020){'ACAD2020'}else{'ACAD2021_2024'}
$modernRefs=if($modern){
    $desktop=Get-ChildItem "$cache/microsoft.windowsdesktop.app.ref.8.0.0/ref/net8.0/*.dll" -File
    $desktop.FullName
    Get-ChildItem "$cache/microsoft.netcore.app.ref.8.0.0/ref/net8.0/*.dll" -File |
        Where-Object Name -NotIn $desktop.Name | Select-Object -ExpandProperty FullName
}
$common = @('mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','WindowsBase')
$slopeRefs = $common + @('System.Xml','System.Xml.Linq') + $api
$imeRefs = $common + @('UIAutomationClient','UIAutomationTypes') + $api

function Invoke-LandscapeCompiler([string]$Destination,[string[]]$References,[string[]]$Sources,[string[]]$Options=@()) {
    $dir = Split-Path $Destination
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $kind = if ($Destination.EndsWith('.exe')) {'exe'} else {'library'}
    $argsList = @('/nologo','/nostdlib+','/platform:x64','/optimize+','/deterministic+',
        '/codepage:65001','/langversion:7.3',"/target:$kind",('/out:"'+$Destination+'"')) + $Options
    if($modern -and $kind -eq 'library'){
        $argsList+='/define:NETCOREAPP'
        $References=$modernRefs+@($References | Where-Object { $_.EndsWith('.dll') })
    }
    $argsList += foreach ($ref in $References) {
        $path = if ($ref.EndsWith('.dll')) { $ref } else { "$fx/$ref.dll" }
        '/reference:"' + (Get-Item -LiteralPath $path).FullName + '"'
    }
    $argsList += foreach ($file in $Sources) { '"' + (Get-Item -LiteralPath $file).FullName + '"' }
    $rsp = Join-Path "$cache$slot" ([IO.Path]::GetFileName($Destination) + '.rsp')
    [IO.File]::WriteAllLines($rsp,$argsList,[Text.UTF8Encoding]::new($true))
    & $csc /noconfig ('@'+$rsp)
    if ($LASTEXITCODE) { throw "Failed to build $Destination" }
    Write-Host "Built $([IO.Path]::GetFileName($Destination))"
}

$slope = "$modules/H2Slope"
$ime = "$modules/CadAutoIME"
$null=New-Item -ItemType Directory -Force -Path "$cache$slot"
$slopeDll = "$slope/$($target.Output)/H2Slope.dll"
$imeDll = "$ime/$($target.Output)/CadAutoIME.dll"
Invoke-LandscapeCompiler $slopeDll $slopeRefs ($sharedFiles+(Get-ChildItem "$slope/*.cs" -File | Sort-Object Name).FullName) $resources
Invoke-LandscapeCompiler $imeDll $imeRefs (Get-ChildItem "$ime/*.cs" -File | Sort-Object Name).FullName @("/define:$imeDefine")
Invoke-LandscapeCompiler "$output/H2C/SvgImport.dll" ($common+$api+@('System.Xml')) (Get-ChildItem "$modules/SvgImport/*.cs" -File).FullName
Copy-Item -LiteralPath $slopeDll -Destination "$output/H2C/H2Slope.dll" -Force
$imeName='CAD_AutoIME_'+$imeDefine.Substring(4).Replace('_','-')+'.dll'
Copy-Item -LiteralPath $imeDll -Destination "$output/H2C/$imeName" -Force
Copy-Item -Path "$source/H2C/*.lsp" -Destination "$output/H2C" -Force
if($AutoCADYear -le 2020){
    foreach($lsp in Get-ChildItem "$output/H2C/*.lsp"){
        [IO.File]::WriteAllText($lsp.FullName,[IO.File]::ReadAllText($lsp.FullName),[Text.Encoding]::GetEncoding(936))
    }
}

if (!$ToolsOnly) {
    $libs = foreach ($line in Get-Content "$PSScriptRoot/LandscapeCad-libs.sha256") {
        $hash,$name = $line -split '\s+'
        if($modern -and $name -like 'System.*'){continue}
        $path = "$PSScriptRoot/lib/net48/$name"
        if ((Get-FileHash $path).Hash -ne $hash) { throw "Invalid library $name" }
        $path
    }
    $cad = if($SdkBand -or $modern){$api+@("$cache/autocad.net.model.$sdk.0/lib/$pack/AcDbMgdBrep.dll")}
        else{foreach ($id in 'accoremgd','acdbmgd','acdbmgdbrep','acmgd') { "$AutoCADInstallDir/$id.dll" }}
    $refs = $common + $cad + $libs + @('Facades/netstandard','PresentationCore','PresentationFramework',
        'System.Xml','System.Xml.Linq','System.Data','System.IO.Compression','System.Web.Extensions',
        'System.Runtime.Serialization','System.Net.Http','Microsoft.CSharp','Microsoft.VisualBasic','System.Xaml')
    $version = ([xml](Get-Content "$source/LandscapeCad.csproj" -Raw)).Project.PropertyGroup.Version
    $attributes = "$cache$slot/BuildVersion.cs"
    @(
        '[assembly: System.Reflection.AssemblyVersion("'+$version+'.0")]'
        '[assembly: System.Reflection.AssemblyFileVersion("'+$version+'.0")]'
        '[assembly: System.Reflection.AssemblyInformationalVersion("'+$version+'")]'
    ) | Set-Content $attributes -Encoding utf8
    $main = "$output/LandscapeCad.dll"
    Invoke-LandscapeCompiler $main $refs (@($attributes)+$sharedFiles+(Get-ChildItem "$source/*.cs","$source/AttributeInPlaceEditor/*.cs" -File).FullName) $resources
    Copy-Item -LiteralPath $libs -Destination $output -Force
    $data = New-Item -ItemType Directory -Path "$output/Data/Dwg/LinePattern/Standard" -Force
    if(Test-Path -LiteralPath "$root/Data/Dwg/LinePattern/Standard"){
        Copy-Item -Path "$root/Data/Dwg/LinePattern/Standard/*.dwg" -Destination $data.FullName -Force
    }else{Write-Warning 'Source-only build without the optional DWG line pattern library.'}
    if ($WithTests) {
        $probe = "$root/tests/LandscapeCadProbe"
        Invoke-LandscapeCompiler "$probe/$($target.Output)/LandscapeCadProbe.dll" ($refs+@($main)) (Get-ChildItem "$probe/*.cs" -File).FullName
    }
}

if ($WithTests -and !$ProbeOnly) {
    $test = "$root/tests/H2C"
    $bin = "$test/bin$slot"
    $compatRefs=$common+@('System.Xml','System.Xml.Linq','System.Web.Extensions')
    Invoke-LandscapeCompiler "$bin/LandscapeHostTests.exe" $compatRefs @("$shared/HostCatalog.cs","$source/ProjectJson.cs","$root/tests/Compatibility/HostTests.cs") $resources
    $units = @('Drawing','Model','SettingsMemory','SlopeGraphic','SlopeAudit') | ForEach-Object { "$slope/$_.cs" }
    Invoke-LandscapeCompiler "$bin/Smoke.dll" $slopeRefs ($units+$sharedFiles+@("$test/H2Slope/Smoke.cs")) $resources
    Invoke-LandscapeCompiler "$bin/HostRuntimeChecks.dll" $imeRefs @("$test/CadAutoIME/HostRuntimeChecks.cs")
    $cases = [ordered]@{
        PolicyTests = 'Policy','Native'
        LanguageTests = 'Native','LanguageProfiles','InputSwitcher','Storage','Policy'
        TangentTests = 'Native','Policy','FocusObserver','TangentRules'
        HostTests = 'HostCompatibility'
    }
    foreach ($name in $cases.Keys) {
        $files = @($cases[$name] | ForEach-Object { "$ime/$_.cs" }) + @("$test/CadAutoIME/$name.cs")
        Invoke-LandscapeCompiler "$bin/$name.exe" ($imeRefs|Where-Object { !$modern -or !$_.EndsWith('.dll') }) $files @("/define:$imeDefine",'/nowarn:0649')
    }
}
