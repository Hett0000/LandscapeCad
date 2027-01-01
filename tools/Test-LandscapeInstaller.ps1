#requires -Version 7.0
# Build a private edition using the same installer code. Only the app ID, folders and Start menu differ.
$ErrorActionPreference='Stop'
function Invoke-LandscapeSetupTest([string]$File,[string]$Label) {
    $log=Join-Path $work "$Label.log"
    $process=Start-Process -FilePath $File -ArgumentList @('/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES','/SP-','/LabAllHosts=1',('/LOG="'+$log+'"')) -WindowStyle Hidden -PassThru -WorkingDirectory $work
    if(!$process.WaitForExit(90000)){throw "Test timed out $Label"}
    if($process.ExitCode -ne 0){
        if(Test-Path $log){Get-Content $log -Tail 15 | Out-Host}
        throw "Test failed $Label code $($process.ExitCode)"
    }
    if((Split-Path $File -Leaf) -eq 'unins000.exe'){
        # The original stub exits before the temporary uninstaller removes its directory.
        for($i=0;$i -lt 120;$i++){
            if((Test-Path $log) -and (Select-String -Path $log -Pattern 'Log closed\.' -Quiet)){break}
            Start-Sleep -Milliseconds 150
        }
        if(!(Select-String -Path $log -SimpleMatch 'Uninstallation process succeeded.' -Quiet)){throw "Uninstall incomplete $log"}
    }
}
function Assert-LandscapeSetup([bool]$Ok,[string]$Name){
    if(!$Ok){throw $Name}
    Write-Output "PASS $Name"
}
$r=& "$PSScriptRoot/Build-LandscapeInstaller.ps1" -TestBuild
$work=(Resolve-Path $r.Workspace).Path
if(!$r.Test -or !$work.StartsWith((Resolve-Path "$PSScriptRoot/obj/setup").Path+'\') -or (Split-Path $work -Leaf) -notmatch '^[a-f0-9]{32}$'){throw 'Invalid test directory'}
$bundle="$work\lab\LandscapeCad2023.bundle"
$years=2020..2026
$printers="$work\lab\模拟用户\$(@($years)[0])\Plotters"
$pc="$printers\LandscapeCad PDF.pc3"
$pm="$printers\PMP Files\LandscapeCad PDF.pmp"
$uninstall="$bundle\Maintenance\unins000.exe"
$reg="HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LandscapeCad.Lab.$(Split-Path $work -Leaf)_is1"
$work
try{
    Invoke-LandscapeSetupTest $r.Installer 'clean'
    Assert-LandscapeSetup ((Test-Path $uninstall) -and (Test-Path $reg)) 'Registered uninstaller'
    $xml=[xml](Get-Content "$bundle/PackageContents.xml" -Raw -Encoding utf8)
    Assert-LandscapeSetup ($xml.ApplicationPackage.Components.Count -eq 7) 'Seven exact simulated targets'
    $catalog=([xml](Get-Content "$PSScriptRoot/../src/Compatibility/Hosts.xml" -Raw)).Hosts
    foreach($hostInfo in $catalog.AutoCAD){
        $release='R'+$hostInfo.release
        $route=@($xml.ApplicationPackage.Components |Where-Object {$_.RuntimeRequirements.SeriesMin -le $release -and $_.RuntimeRequirements.SeriesMax -ge $release})
        if($route.Count -ne 1){throw "Ambiguous route $release"}
        $main=$route[0].SelectSingleNode('ComponentEntry[@AppType=".Net"]')
        Assert-LandscapeSetup ($main.LoadOnAutoCADStartup -eq 'True') "Startup enabled $release"
        $ui=$route[0].SelectSingleNode('ComponentEntry[contains(@ModuleName,".cuix")]')
        Assert-LandscapeSetup ($ui -and (Test-Path "$bundle/$($ui.ModuleName)")) "Attribute editor $release"
        $dir=Split-Path "$bundle/$($main.ModuleName)"
        . "$PSScriptRoot/CadHost.ps1"
        $expected=(Get-LandscapeBand $hostInfo.year).Release
        $dlls=Get-Item "$dir/LandscapeCad.dll","$dir/H2C/*.dll"
        if($dlls.Count -ne 4){throw 'Missing components'}
        foreach($dll in $dlls){
            $asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll.FullName))
            $refs=@($asm.GetReferencedAssemblies()|Where-Object Name -in 'acmgd','accoremgd','acdbmgd','acdbmgdbrep')
            if(!$refs.Count -or ($refs |Where-Object {$_.Version.ToString(2) -ne $expected})){throw "API mismatch $dll"}
        }
        "PASS AutoCAD $($hostInfo.year) $release -> $expected"
    }
    $stage="$work\stage"
    $source=Get-ChildItem "$stage/Contents" -File -Recurse
    foreach($file in $source) {
        $path=Join-Path $bundle ([IO.Path]::GetRelativePath($stage,$file.FullName))
        if((Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash){throw "Damaged file $path"}
    }
    $manifest=Get-Content "$stage/Contents/Windows/build.json" -Raw|ConvertFrom-Json -AsHashtable
    if($manifest.PublicRelease){
        $expected=@($manifest.SHA256.Keys)+@('Windows/使用说明.txt','Windows/build.json','Windows/LICENSE','Windows/README.md',
            'Windows/THIRD_PARTY_NOTICES.md','Windows/Plotters/LandscapeCad PDF.pc3','Windows/Plotters/PMP Files/LandscapeCad PDF.pmp')
        $expected+=@(Get-ChildItem "$PSScriptRoot/lib/net48/licenses/*.txt"|ForEach-Object {"Windows/licenses/$($_.Name)"})
        $actual=@($source|ForEach-Object {[IO.Path]::GetRelativePath("$stage/Contents",$_.FullName).Replace('\','/')})
        Assert-LandscapeSetup (!(Compare-Object $expected $actual) -and !($actual -match '\.(dwg|xlsx|png|pdf|bak|pdb)$')) "$($source.Count) public files match manifest, no private assets"
    }else{
        Assert-LandscapeSetup ($source.Count -ge 90) "$($source.Count) matching installed files"
    }
    Assert-LandscapeSetup ((Test-Path $pc) -and (Test-Path $pm)) 'Plotter pair present'
    foreach($year in $years){
        $base="$work\lab\模拟用户\$year\Plotters"
        Assert-LandscapeSetup ((Test-Path "$base\LandscapeCad PDF.pc3") -and (Test-Path "$base\PMP Files\LandscapeCad PDF.pmp")) "Plotters $year"
    }
    Invoke-LandscapeSetupTest $r.Installer 'repair'
    $ledger=Get-Content -LiteralPath "$bundle/Maintenance/plotters.txt" -Encoding utf8
    foreach($year in $years){
        $base="$work\lab\模拟用户\$year\Plotters"
        Assert-LandscapeSetup ($ledger -contains "$base\LandscapeCad PDF.pc3" -and $ledger -contains "$base\PMP Files\LandscapeCad PDF.pmp") "Owned paths $year"
    }
    Invoke-LandscapeSetupTest $uninstall 'remove'
    foreach($year in $years){
        $base="$work\lab\模拟用户\$year\Plotters"
        Assert-LandscapeSetup (!(Test-Path "$base\LandscapeCad PDF.pc3") -and !(Test-Path "$base\PMP Files\LandscapeCad PDF.pmp")) "Uninstalled plotters $year"
    }
    Assert-LandscapeSetup (!(Test-Path $reg) -and !(Test-Path $bundle) -and !(Test-Path $pc) -and !(Test-Path $pm)) 'Repair then uninstall clears only installed files'
    [void][IO.Directory]::CreateDirectory($printers)
    [IO.File]::WriteAllText($pc,'existing PC3')
    Invoke-LandscapeSetupTest $r.Installer 'existing'
    Assert-LandscapeSetup (([IO.File]::ReadAllText($pc) -eq 'existing PC3') -and (Test-Path $pm)) 'Pre-existing PC3 preserved at install'
    [IO.File]::WriteAllText($pm,'changed PMP')
    [IO.File]::WriteAllText("$bundle\Contents\Windows\用户图纸.dwg",'user data')
    Invoke-LandscapeSetupTest $uninstall 'preserve'
    Assert-LandscapeSetup (([IO.File]::ReadAllText($pc) -eq 'existing PC3') -and ([IO.File]::ReadAllText($pm) -eq 'changed PMP')) 'Pre-existing and modified profiles retained'
    Assert-LandscapeSetup ((Test-Path "$bundle\Contents\Windows\用户图纸.dwg") -and !(Test-Path $reg) -and !(Test-Path "$bundle\PackageContents.xml")) 'User drawing preserved and registration removed'
    Invoke-LandscapeSetupTest $r.Installer 'reinstall'
    Assert-LandscapeSetup ((Test-Path $reg) -and (Test-Path "$bundle\PackageContents.xml")) 'Reinstall alongside retained data'
    Invoke-LandscapeSetupTest $uninstall 'final'
    Assert-LandscapeSetup (([IO.File]::ReadAllText("$bundle\Contents\Windows\用户图纸.dwg") -eq 'user data') -and
        ([IO.File]::ReadAllText($pc) -eq 'existing PC3') -and ([IO.File]::ReadAllText($pm) -eq 'changed PMP') -and !(Test-Path $reg)) 'Final uninstall preserves originals'
}finally{
    if((Test-Path $uninstall) -and (Test-Path $reg)){Invoke-LandscapeSetupTest $uninstall 'cleanup'}
}
