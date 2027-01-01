param(
    [string]$AutoCADInstallDir,
    [string]$Locale = 'zh-CN',
    [string]$TemplatePath,
    [string]$WorkDirectory = [System.IO.Path]::GetTempPath(),
    [switch]$Sheets,
    [switch]$Grid,
    [switch]$H2C,
    [switch]$LayerControl,
    [switch]$PrintRefresh,
    [switch]$DirectoryEdit,
    [switch]$SdkBand,
    [string]$ProjectTree,
    [switch]$FrameRecognition,
    [switch]$IndexReview,
    [switch]$IndexStyle,
    [switch]$ProjectSelection,
    [string]$TemplateSamples,
    [switch]$GuideAlignment,
    [switch]$BlockText,
    [switch]$MenuOrder,
    [switch]$LayoutMaterial,
    [switch]$WaterHoles,
    [switch]$PavingLayout,
    [switch]$AttributeSidebar,
    [switch]$AttributeHoles,
    [int]$AutoCADYear=2023
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/CadHost.ps1"
$targetHost=Resolve-LandscapeBuildTarget $AutoCADYear $AutoCADInstallDir
$AutoCADInstallDir=$targetHost.Directory
$repo = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$engine = Join-Path $AutoCADInstallDir 'accoreconsole.exe'
if (!$TemplatePath) {
    $TemplatePath = Join-Path $AutoCADInstallDir "UserDataCache\$($Locale.ToLowerInvariant())\Template\acadiso.dwt"
}
$built=if($SdkBand){Get-LandscapeBand $AutoCADYear}else{$targetHost}
$plugin = Join-Path $repo "src/LandscapeCad/$($built.Output)/LandscapeCad.dll"
$probe = Join-Path $repo "tests/LandscapeCadProbe/$($built.Output)/LandscapeCadProbe.dll"

foreach ($path in @($engine, $TemplatePath, $plugin, $probe)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing required file: $path" }
}

$run = Join-Path (Resolve-Path -LiteralPath $WorkDirectory).Path ("LandscapeCadSmoke-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
$drawing = Join-Path $run 'seed.dwg'
$script = Join-Path $run 'smoke.scr'
Copy-Item -LiteralPath $TemplatePath -Destination $drawing
Copy-Item -LiteralPath $plugin, $probe -Destination $run
Copy-Item -LiteralPath (Join-Path (Split-Path $plugin) 'Data') -Destination $run -Recurse
Copy-Item -LiteralPath (Join-Path (Split-Path $plugin) 'H2C') -Destination $run -Recurse
foreach ($dependency in 'PdfSharp','NetTopologySuite','System.Memory','System.Buffers','System.Numerics.Vectors','System.Runtime.CompilerServices.Unsafe') {
    if($AutoCADYear -ge 2025 -and $dependency -like 'System.*'){continue}
    Copy-Item -LiteralPath (Join-Path (Split-Path $plugin) ($dependency + '.dll')) -Destination $run
}
$testCommand = 'LANDCAD_SMOKE'
if ($PrintRefresh) {
    $testCommand = 'LS_PRINT_REFRESH_TEST'
} elseif ($DirectoryEdit) {
    $testCommand = 'LS_DIRECTORY_EDIT_TEST'
} elseif ($ProjectSelection) {
    if($TemplateSamples){
        $samples=New-Item -ItemType Directory -Path "$run/templates"
        Copy-Item -Path "$TemplateSamples/G2-A*.dwg" -Destination $samples.FullName
    }
    $testCommand = 'LS_PROJECT_SELECTION_TEST'
} elseif ($GuideAlignment) {
    $testCommand = 'LS_GUIDE_ALIGNMENT_TEST'
} elseif ($IndexStyle) {
    $testCommand = 'LS_INDEX_STYLE_TEST'
} elseif ($IndexReview) {
    $testCommand = 'LS_INDEX_REVIEW_TEST'
} elseif ($WaterHoles) {
    Copy-Item -LiteralPath (Join-Path $repo 'Plants/水系环做法示意图_t20V9.dwg') -Destination (Join-Path $run 'water.dwg')
    $testCommand = 'LS_WATER_HOLES_TEST'
} elseif ($PavingLayout) {
    $testCommand = 'LS_PAVING_LAYOUT_TEST'
} elseif ($LayoutMaterial) {
    $testCommand = 'LS_LAYOUT_MATERIAL_TEST'
} elseif ($MenuOrder) {
    $testCommand = 'LS_MENU_ORDER_TEST'
} elseif ($BlockText) {
    $testCommand = 'LS_BLOCK_TEXT_TEST'
} elseif ($AttributeSidebar) {
    $testCommand = 'LS_ATTRIBUTE_SIDEBAR_TEST'
} elseif ($AttributeHoles) {
    $testCommand = 'LS_ATTRIBUTE_HOLES_TEST'
} elseif ($ProjectTree) {
    $source = (Resolve-Path -LiteralPath $ProjectTree).Path
    $copy = Join-Path $run 'project'
    foreach ($file in Get-ChildItem -LiteralPath $source -Filter '*.dwg' -File -Recurse) {
        $target = Join-Path $copy $file.FullName.Substring($source.Length).TrimStart('\')
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target
    }
    $testCommand = if($FrameRecognition){'LS_FRAME_RECOGNITION_TEST'}else{'LS_PROJECT_TREE_TEST'}
} elseif ($Grid) {
    $testCommand = 'LS_GRID_TEST'
} elseif ($Sheets) {
    $plants = Join-Path $repo 'Plants'
    $site = Get-ChildItem -LiteralPath $plants -Filter 'LS-2.1~4.1 *.dwg' | Select-Object -First 1
    $symbols = Join-Path $plants (([string]::Concat([char[]](0x7d22,0x5f15,0x7b26,0x53f7))) + '.dwg')
    Copy-Item -LiteralPath $site.FullName -Destination (Join-Path $run 'site.dwg')
    Copy-Item -LiteralPath $symbols -Destination (Join-Path $run 'symbol.dwg')
    $testCommand = 'LS_SHEET_TEST'
}
# Keep the script ASCII while letting CAD resolve the drawing folder with its native path encoding.
if ($LayerControl) {
    $cases=Get-Content -LiteralPath (Join-Path $repo 'tests/LandscapeCadProbe/H2cSmoke.scr')
    $start=[array]::IndexOf($cases,'; LAYER_CONTROL_CASES')
    if($start -lt 0){throw 'Missing layer cases'}
    @(
        $cases[0..3]
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "LandscapeCadProbe.dll"))'
        '(progn (setq lsht:dir (strcat (getvar "DWGPREFIX") "H2C/")) (load (strcat lsht:dir "tools.lsp")) (lsht:load "quick_layer.lsp"))'
        $cases[($start+1)..($cases.Length-1)]
    ) | Set-Content -LiteralPath $script -Encoding ASCII
} elseif ($H2C) {
    if ($Grid -or $Sheets -or $ProjectTree) { throw 'Run -H2C separately.' }
    '<svg width="100" height="100"><path d="M0 0 L100 50 L0 100 Z" stroke="red" fill="none"/></svg>' |
        Set-Content -LiteralPath (Join-Path $run 'sample.svg') -Encoding ASCII
    Copy-Item -LiteralPath (Join-Path $run 'sample.svg') -Destination (Join-Path $run 'sample 33.svg')
    Copy-Item -LiteralPath (Join-Path $repo 'tests/LandscapeCadProbe/H2cSmoke.scr') -Destination $script
} else {
    @(
        '_.FILEDIA', '0',
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "LandscapeCad.dll"))',
        'LANDCAD_HOSTINFO',
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "LandscapeCadProbe.dll"))',
        $testCommand, '_.QUIT', '_N', ''
    ) | Set-Content -LiteralPath $script -Encoding ASCII
}

$engineLog = Join-Path $run 'console.log'
$processOptions = @{
    FilePath = $engine
    ArgumentList = @('/i', ('"' + $drawing + '"'), '/s', ('"' + $script + '"'), '/l', $Locale)
    WorkingDirectory = $run
    WindowStyle = 'Hidden'
    RedirectStandardOutput = $engineLog
    PassThru = $true
}
$process = Start-Process @processOptions
if (!$process.WaitForExit(120000)) {
    $process.Kill()
    throw "AutoCAD Core Console timed out. Log: $engineLog"
}
if (!(Select-String -LiteralPath $engineLog -Encoding Unicode -SimpleMatch "AutoCAD $AutoCADYear  R$($targetHost.Release)" -Quiet)) {
    throw "Host identity check failed. Log: $engineLog"
}
if ($H2C -or $LayerControl) {
    $lines = Get-Content -LiteralPath $engineLog -Encoding Unicode
    $checks=@('nested_zero','nested_named','nested_undo','inherited_lisp','outer_layer','all_zero','inherited_isolate','layer_timing')
    if($H2C){$checks+='modules','layer','layercontrol','lock','undo','block','svgpicker','svg','slope','audit','ime'}
    foreach ($check in $checks) {
        if ($lines -notcontains "H2C_PASS $check" -or $process.ExitCode -ne 0) {
            throw "H2C $check failed. Log: $engineLog"
        }
        Write-Output "PASS H2C $check"
    }
    Write-Output "Artifacts: $run"
    return
}
if ($PrintRefresh -or $DirectoryEdit -or $ProjectSelection -or $GuideAlignment -or $IndexStyle -or $IndexReview -or $WaterHoles -or $PavingLayout -or $Sheets -or $ProjectTree -or $Grid -or $MenuOrder -or $LayoutMaterial -or $BlockText -or $AttributeSidebar -or $AttributeHoles) {
    $reportFile = if ($ProjectSelection -or $ProjectTree -or $IndexReview) { 'tree.txt' } else { 'report.txt' }
    $report = Get-Content -LiteralPath (Join-Path $run $reportFile) -Encoding UTF8
    $report | Where-Object { $_ -match '^(PASS|Summary) ' }
    if ($process.ExitCode -ne 0 -or $report[-1] -ne 'Done') {
        $report | Select-Object -Last 8
        throw "Plugin checks did not pass. Artifacts: $run"
    }
    Write-Output "Artifacts: $run"
    return
}
$result = Join-Path $run 'landscape-smoke-result.txt'
if (Test-Path -LiteralPath $result -PathType Leaf) {
    $message = Get-Content -LiteralPath $result -Raw -Encoding UTF8
    Write-Output $message.Trim()
    if ($process.ExitCode -eq 0 -and $message.StartsWith('PASS:')) {
        Write-Output "Artifacts: $run"
        return
    }
}
if (Test-Path -LiteralPath $engineLog -PathType Leaf) {
    Get-Content -LiteralPath $engineLog -Encoding Unicode | Select-Object -Last 35
}
throw "Landscape CAD smoke test did not pass. Artifacts: $run"
