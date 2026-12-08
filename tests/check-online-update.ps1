param(
    [string]$SourceRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$Version = '0.1.41',
    [string]$OldVersion = '0.1.39'
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$work = Join-Path ([IO.Path]::GetTempPath()) ('QuickHide-online-update-' + [Guid]::NewGuid().ToString('N'))
$downloads = Join-Path $work 'downloads'
New-Item -ItemType Directory -Path $downloads | Out-Null
$exe = Join-Path $work 'OnlineUpdateCheck.exe'
& $compiler /nologo /target:exe /r:System.dll /r:System.Core.dll "/out:$exe" (Join-Path $PSScriptRoot 'OnlineUpdateCheck.cs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $exe (Join-Path $SourceRoot "dist\quickHide-$Version.exe") (Join-Path $SourceRoot "dist\quickHide-$OldVersion.exe") $downloads
exit $LASTEXITCODE
