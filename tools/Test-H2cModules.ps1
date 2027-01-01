#requires -Version 7.0
param(
    [string]$AutoCADInstallDir,
    [ValidateSet('All','QuickBlock','QuickLayer','H2Slope','CadAutoIME')][string]$Module='All',
    [switch]$Stress,
    [int]$AutoCADYear=2023
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$tests="$root/tests/H2C"
. "$PSScriptRoot/CadHost.ps1"
$targetHost=Resolve-LandscapeBuildTarget $AutoCADYear $AutoCADInstallDir
$AutoCADInstallDir=$targetHost.Directory
$bin="$tests/bin$($targetHost.Slot)"
$build="$root/src/LandscapeCad/$($targetHost.Output)"
$run=(New-Item -ItemType Directory -Path "$tests/obj/run-$([guid]::NewGuid().ToString('N'))" -Force).FullName
Write-Host "Test logs $run"
Copy-Item -LiteralPath "$build/H2C" -Destination $run -Recurse
$init='(progn (setq lsht:dir (strcat (getvar "DWGPREFIX") "H2C/")) (load (strcat lsht:dir "tools.lsp")) (lsht:setup) (princ))'

function Invoke-H2cCase([string]$Name,[string]$Drawing,[string[]]$Commands,[string[]]$Markers) {
    $dwg="$run/$Drawing.dwg"
    if (!(Test-Path $dwg)) { Copy-Item -LiteralPath "$tests/H2Slope/empty.dwg" -Destination $dwg }
    $scr="$run/$Name.scr"
    $log="$run/$Name.log"
    @('_.FILEDIA','0') + $Commands | Set-Content -LiteralPath $scr -Encoding ascii
    $p=Start-Process -FilePath "$AutoCADInstallDir/accoreconsole.exe" -WorkingDirectory $run -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -ArgumentList @('/i',('"'+$dwg+'"'),'/s',('"'+$scr+'"'),'/l','zh-CN')
    if (!$p.WaitForExit(150000)) { $p.Kill(); throw "Timeout $log" }
    $text=Get-Content $log -Raw -Encoding Unicode
    if ($p.ExitCode -ne 0 -or !$text -or $text -match 'H2_\w+_FAIL|RESULT=FAIL') { throw "Failed $log" }
    foreach($marker in $Markers) {
        if (!$text.Contains($marker)) { throw "Missing $marker in $log" }
        Write-Host "PASS $marker"
    }
}

if ($Module -in 'All','CadAutoIME') {
    foreach ($case in 'PolicyTests','LanguageTests','TangentTests','HostTests') {
        $params=@()
        if ($case -eq 'HostTests') { $params=@('2021-2024') }
        if ($case -eq 'LanguageTests') { $params=@("$run/profiles") }
        $lines=@(& "$bin/$case.exe" @params)
        $lines | Set-Content "$run/$case.txt"
        if ($LASTEXITCODE -ne 0 -or !($lines -match '^TOTAL \d+ PASS')) { throw "Failed $case" }
        $lines -match '^TOTAL \d+ PASS'
    }
    Copy-Item "$bin/HostRuntimeChecks.dll" $run
    Invoke-H2cCase ime AutoIME-multihost-test @($init,'(lsht:run "IMESTATUS")',
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "HostRuntimeChecks.dll"))','CAIHOSTVERIFY') @('RESULT=PASS')
    if (!(Select-String -LiteralPath "$run/host-runtime.txt" -SimpleMatch "$run\H2C\CAD_AutoIME_2021-2024.dll" -Quiet)) { throw 'Unexpected AutoIME assembly path' }
}

if ($Module -in 'All','QuickBlock') {
    Copy-Item "$tests/QuickBlock/smoke.lsp" "$run/qb.lsp"
    $large=if ($Stress) {'T'} else {'nil'}
    Invoke-H2cCase block block @($init,'(load (strcat (getvar "DWGPREFIX") "qb.lsp"))',"(qbtest:run $large)",'(qbtest:finish)','_.QUIT','_N') @()
    $report=Get-Content "$run/results.txt"
    $report
    $required=@('mixed','name','all-locked','tilted','polyline','settings','rollback')
    if ($Stress) { $required+='large' }
    if ($report[-1] -ne 'DONE' -or ($report -match '^FAIL ') -or ($required | Where-Object {"PASS $_" -notin $report})) { throw 'QuickBlock failed' }
}

if ($Module -in 'All','QuickLayer') {
    Copy-Item "$tests/QuickLayer/smoke.lsp" "$run/ql.lsp"
    $load='(load (strcat (getvar "DWGPREFIX") "ql.lsp"))'
    Invoke-H2cCase seed source @($load,'(qltest:seed)','_.QSAVE','_.QUIT','_N') @()
    Invoke-H2cCase layer layer @($init,$load,'(qltest:run)','_.QUIT','_N') @('QLAY_LOCAL_OK','QLAY_XREF_OK','QLAY_READONLY_OK')
    if(Test-Path "$build/LandscapeCad.dll") {
        Copy-Item -Path "$build/*.dll" -Destination $run
        $main='(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "LandscapeCad.dll"))'
        $locked='(if (and (/= 0 (logand 4 (cdr (assoc 70 (tblsearch "LAYER" qltest:host))))) (= 0 (logand 4 (cdr (assoc 70 (tblsearch "LAYER" "0")))))) (prompt "\nQQ_XREF_LOCK_OK\n"))'
        $restored='(if (= 0 (logand 4 (cdr (assoc 70 (tblsearch "LAYER" qltest:host))))) (prompt "\nQQ_XREF_UNDO_OK\n"))'
        Invoke-H2cCase layercontrol control @($main,$init,$load,'(qltest:run)','_.ZOOM','_E','QQ','2,3','L',$locked,'_.U',$restored,'_.QUIT','_N') @('QQ_XREF_LOCK_OK','QQ_XREF_UNDO_OK')
    }
}

if ($Module -in 'All','H2Slope') {
    Copy-Item "$bin/Smoke.dll" $run
    $load='(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "Smoke.dll"))'
    Invoke-H2cCase create slope @($load,'H2SMOKE','_.QSAVE','_.QUIT','_N') @('H2_SMOKE_OK','H2_AUDIT_OK')
    Invoke-H2cCase reopen slope @($load,'H2SMOKEREOPEN','_.QUIT','_N') @('H2_REOPEN_OK')
    Invoke-H2cCase detach slope @($load,$init,'(lsht:run "H2SPCHECK")','H2SMOKEPICK','H2SPDETACH','A','H2SMOKEDETACHED','_U','H2SMOKEUNDO','_.QUIT','_N') @('H2_DETACH_OK','H2_UNDO_OK')
}
