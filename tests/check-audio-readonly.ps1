# Read-only check against the local Windows audio service; no app, mute or suspend calls.
param([string]$SourceRoot = (Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$work = Join-Path ([IO.Path]::GetTempPath()) ('QuickHide-audio-readonly-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$exe = Join-Path $work 'AudioInteropCheck.exe'
& $compiler /nologo /target:exe /main:AudioInteropCheck /r:System.dll /r:System.Core.dll "/out:$exe" (Join-Path $SourceRoot 'src\AudioMuter.cs') (Join-Path $PSScriptRoot 'AudioInteropCheck.cs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $exe
exit $LASTEXITCODE
