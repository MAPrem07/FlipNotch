# Builds dist\FlipNotch.exe with the C# compiler that ships with Windows. Nothing to install.
$out = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force $out | Out-Null
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize "/win32icon:$PSScriptRoot\assets\FlipNotch.ico" "/out:$out\FlipNotch.exe" (Join-Path $PSScriptRoot 'FlipNotch.cs')
exit $LASTEXITCODE
