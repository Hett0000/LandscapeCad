#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$AutodeskRoot="$env:ProgramFiles/Autodesk",
    [string]$TangentRoot="C:\Tangent",
    [switch]$Json
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/CadHost.ps1"
$catalog=[xml](Get-Content "$PSScriptRoot/../src/Compatibility/Hosts.xml" -Raw -Encoding utf8)
$targets=foreach($row in $catalog.Hosts.AutoCAD){
    $dir=Join-Path $AutodeskRoot "AutoCAD $($row.year)"
    if(!(Test-Path -LiteralPath $dir)){continue}
    try { Get-LandscapeTarget $row.year $dir }
    catch { [pscustomobject]@{Year=$row.year;Directory=$dir;Buildable=$false;Error=$_.Exception.Message} }
}
$kernels=if(Test-Path -LiteralPath $TangentRoot){
    foreach($file in Get-ChildItem -Path "$TangentRoot/*/sys*x64/tch_kernal.arx" -File){
        if($file.Directory.Name -notmatch '^sys(\d+)x64$'){continue}
        $major=$Matches[1]
        if(!($catalog.Hosts.AutoCAD.release -like "$major.*")){continue}
        $hash=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        $known=$catalog.Hosts.Tangent | Where-Object { $_.major -eq $major -and $_.sha256 -eq $hash }
        [pscustomobject]@{Product=$file.Directory.Parent.Name;Core=$file.Directory.Name;KnownKernel=($null -ne $known)
            Path=$file.FullName;SHA256=$hash}
    }
}
if($Json){[ordered]@{AutoCAD=@($targets);Tangent=@($kernels)}|ConvertTo-Json -Depth 4;return}
$targets|Format-Table Year,Release,Runtime,Buildable,Console,Directory,Error -AutoSize
$kernels|Format-Table Product,Core,KnownKernel,Path -AutoSize
Write-Output 'Buildable = compiler configured. KnownKernel = exact fingerprint match. Neither means host validation.'
