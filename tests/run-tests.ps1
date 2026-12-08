# Runs isolated HideEngine/Config and autorun regression harnesses with Framework csc.
# Examples (from any directory):
#   powershell -NoProfile -File D:\code\hide\QuickHide\tests\run-tests.ps1
#   powershell -NoProfile -File .\run-tests.ps1 -SourceRoot D:\code\hide\QuickHide -OutputTemp D:\temp
# SourceRoot may be the project directory or its src directory. OutputTemp is a
# parent directory; each run creates its own isolated child with copied sources,
# harness executable and scratch data. No app build, NuGet, network or native mocks.
[CmdletBinding()]
param(
    [string] $SourceRoot = '',
    [string] $OutputTemp = [System.IO.Path]::GetTempPath()
)
$ErrorActionPreference = 'Stop'
try {
    if (!$SourceRoot) { $SourceRoot = Split-Path -Parent $PSScriptRoot }
    $sourceDir = (Resolve-Path -LiteralPath $SourceRoot).Path
    if (Test-Path -LiteralPath (Join-Path $sourceDir 'src') -PathType Container) {
        $sourceDir = Join-Path $sourceDir 'src'
    }
    foreach ($name in @('HideEngine.cs', 'Config.cs', 'Autorun.cs')) {
        if (!(Test-Path -LiteralPath (Join-Path $sourceDir $name) -PathType Leaf)) {
            throw "Missing source: $sourceDir\$name"
        }
    }
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (!(Test-Path -LiteralPath $compiler)) {
        $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
    }
    if (!(Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.x csc.exe not found.' }
    $runDir = Join-Path ([System.IO.Path]::GetFullPath($OutputTemp)) ('QuickHide-regression-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $runDir
    $dataDir = Join-Path $runDir 'scratch'
    $null = New-Item -ItemType Directory -Path $dataDir
    # Snapshot the production sources; never rewrite anything in src.
    foreach ($name in @('HideEngine.cs', 'Config.cs', 'Autorun.cs')) {
        Copy-Item -LiteralPath (Join-Path $sourceDir $name) -Destination (Join-Path $runDir $name)
    }
    Write-Host "Harness artifacts and scratch: $runDir"
    $exe = Join-Path $runDir 'QuickHide.RegressionTests.exe'
    $compileArgs = @('/nologo', '/noconfig', '/langversion:5', '/target:exe',
        '/main:RegressionTests', '/r:System.dll', '/r:System.Core.dll',
        '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', "/out:$exe",
        (Join-Path $runDir 'HideEngine.cs'), (Join-Path $runDir 'Config.cs'),
        (Join-Path $PSScriptRoot 'Mocks.cs'), (Join-Path $PSScriptRoot 'RegressionTests.cs'))
    & $compiler @compileArgs
    if ($LASTEXITCODE -ne 0) { throw "Harness compilation failed (exit $LASTEXITCODE)." }
    Write-Host 'Running mocked regression harness only.'
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $exe
    $startInfo.Arguments = '"' + $dataDir + '"'
    $startInfo.WorkingDirectory = $runDir
    $startInfo.UseShellExecute = $false
    $child = New-Object System.Diagnostics.Process
    $child.StartInfo = $startInfo
    $null = $child.Start()
    if (!$child.WaitForExit(60000)) {
        $child.Kill()
        throw 'Harness exceeded 60 seconds and was terminated.'
    }
    $code = $child.ExitCode
    if ($code -ne 0) { throw "Harness failed (exit $code). Artifacts: $runDir" }

    $autorunExe = Join-Path $runDir 'QuickHide.AutorunTests.exe'
    $autorunArgs = @('/nologo', '/noconfig', '/langversion:5', '/target:exe',
        '/main:AutorunTests', '/r:System.dll', '/r:System.Core.dll', '/r:System.Xml.dll',
        "/out:$autorunExe", (Join-Path $runDir 'Autorun.cs'),
        (Join-Path $PSScriptRoot 'AutorunTests.cs'))
    & $compiler @autorunArgs
    if ($LASTEXITCODE -ne 0) { throw "Autorun harness compilation failed (exit $LASTEXITCODE)." }
    Write-Host 'Running autorun mocks only; scheduled tasks and registry are untouched.'
    & $autorunExe
    exit $LASTEXITCODE
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 2
}
