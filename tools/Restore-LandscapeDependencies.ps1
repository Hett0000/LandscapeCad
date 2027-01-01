#requires -Version 7.0
# Populate the same verified inputs used by the offline compiler. No CAD installation required.
[CmdletBinding()]
param([string]$PackageDirectory)
$ErrorActionPreference='Stop'
$cache=[IO.Path]::GetFullPath("$PSScriptRoot/../src/H2C/obj/offline")
$libs="$PSScriptRoot/lib/net48"
if($PackageDirectory){$PackageDirectory=(Resolve-Path -LiteralPath $PackageDirectory).Path}
foreach($path in $cache,$libs){[void][IO.Directory]::CreateDirectory($path)}

function Get-LandscapePackageFile([string]$Name,[string]$Destination){
    if($PackageDirectory){
        Copy-Item -LiteralPath (Join-Path $PackageDirectory $Name) -Destination $Destination
    }else{
        if($Name -notmatch '^(.+?)\.(\d+(?:\.\d+){2,3})\.nupkg$'){throw "Unexpected package name $Name"}
        $uri="https://api.nuget.org/v3-flatcontainer/$($Matches[1])/$($Matches[2])/$Name"
        Invoke-WebRequest -Uri $uri -OutFile $Destination -MaximumRetryCount 2
    }
}
function Install-LandscapeInput([string]$Name,[string]$Destination,[string]$Hash,[string]$Entry){
    if((Test-Path -LiteralPath $Destination) -and (Get-FileHash -LiteralPath $Destination).Hash -eq $Hash){return}
    $temp="$Destination.$([guid]::NewGuid().ToString('N')).tmp"
    try{
        if($Entry){
            Get-LandscapePackageFile $Name "$temp.zip"
            $zip=[IO.Compression.ZipFile]::OpenRead("$temp.zip")
            try{
                $part=$zip.GetEntry($Entry)
                if(!$part){throw "Missing $Entry in $Name"}
                [IO.Compression.ZipFileExtensions]::ExtractToFile($part,$temp)
            }finally{$zip.Dispose()}
        }else{Get-LandscapePackageFile $Name $temp}
        if((Get-FileHash -LiteralPath $temp).Hash -ne $Hash){throw "SHA-256 mismatch for $Name. Check the package source."}
        [IO.File]::Move($temp,$Destination,$true)
    }finally{
        [IO.File]::Delete($temp)
        [IO.File]::Delete("$temp.zip")
    }
}
foreach($line in Get-Content "$PSScriptRoot/H2C-packages.sha256"){
    $hash,$name=$line -split '\s+'
    if($name -notmatch '^[a-z0-9.]+\.nupkg$'){throw "Invalid package $name"}
    Install-LandscapeInput $name "$cache/$name" $hash
}
$packages=@{
    'NetTopologySuite.dll'=@('nettopologysuite.2.5.0','netstandard2.0')
    'PdfSharp.dll'=@('pdfsharp.1.50.5147','net20')
    'System.Buffers.dll'=@('system.buffers.4.5.1','net461')
    'System.Memory.dll'=@('system.memory.4.5.4','net461')
    'System.Numerics.Vectors.dll'=@('system.numerics.vectors.4.5.0','net46')
    'System.Runtime.CompilerServices.Unsafe.dll'=@('system.runtime.compilerservices.unsafe.4.5.3','net461')
}
foreach($line in Get-Content "$PSScriptRoot/LandscapeCad-libs.sha256"){
    $hash,$name=$line -split '\s+'
    if(!$packages.ContainsKey($name)){throw "Missing library mapping for $name"}
    $package,$framework=$packages[$name]
    Install-LandscapeInput "$package.nupkg" "$libs/$name" $hash "lib/$framework/$name"
}
Write-Output 'LandscapeCad dependencies verified.'
