# Shared by discovery, compilation and both test runners. Read metadata without loading CAD.
function Get-LandscapeTarget {
    param([int]$Year=2023,[string]$InstallDir)
    $matrix=[xml](Get-Content -LiteralPath "$PSScriptRoot/../src/Compatibility/Hosts.xml" -Raw -Encoding utf8)
    $row=$matrix.Hosts.AutoCAD | Where-Object year -eq "$Year"
    if (!$row) { throw "AutoCAD $Year is not in Hosts.xml" }
    if (!$InstallDir) { $InstallDir=Join-Path $env:ProgramFiles "Autodesk/AutoCAD $Year" }
    $dir=(Resolve-Path -LiteralPath $InstallDir).Path
    foreach($id in 'acdbmgd','accoremgd','acdbmgdbrep','acmgd'){
        $identity=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $dir "$id.dll"))
        if ($identity.Name -ne $id -or $identity.Version.ToString(2) -ne $row.release){
            throw "AutoCAD $Year expects $id R$($row.release), found $identity in $dir"
        }
    }
    $config=Join-Path $dir 'acdbmgd.runtimeconfig.json'
    $runtime=if(Test-Path -LiteralPath $config){
        (Get-Content -LiteralPath $config -Raw | ConvertFrom-Json).runtimeOptions.tfm
    } elseif($row.runtimes -eq 'net48') { 'net48' } else { 'unknown' }
    $buildable=$row.build -and ($row.runtimes -split ',') -contains $runtime
    $slot=if($Year -eq 2023){''}else{"/AutoCAD$Year"}
    [pscustomobject]@{
        Year=$Year; Release=$row.release; Runtime=$runtime; Directory=$dir; Buildable=$buildable
        Slot=$slot; Output="bin/Release$slot/$($row.build)"; Console=(Test-Path -LiteralPath "$dir/accoreconsole.exe")
    }
}

function Get-LandscapeBand([ValidateRange(2020,2026)][int]$Year) {
    $release=if($Year -eq 2020){'23.1'}elseif($Year -lt 2025){'24.0'}else{'25.0'}
    $tfm=if($Year -ge 2025){'net8.0'}else{'net48'}
    $slot='/R'+$release
    [pscustomobject]@{Release=$release;Runtime=$tfm;Slot=$slot;Output="bin/Release$slot/$tfm"}
}

function Resolve-LandscapeBuildTarget {
    param([int]$Year,[string]$InstallDir)
    $target=Get-LandscapeTarget $Year $InstallDir
    if (!$target.Buildable) { throw "AutoCAD $Year R$($target.Release) $($target.Runtime) is inventory only. No matching build toolchain enabled." }
    return $target
}
