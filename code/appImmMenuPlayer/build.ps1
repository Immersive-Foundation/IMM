$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "csc.exe not found: $csc" }
$out = Join-Path $here "ImmPlayer.exe"
& $csc /nologo /target:winexe /optimize+ /out:$out /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $here "ImmPlayer.cs")
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }
Write-Host "built $out"
