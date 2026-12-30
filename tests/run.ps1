# Compiles the app with its monitor, mouse, clock and keyboard calls swapped for fakes, then runs every scenario at once.
param([string]$Source = "$PSScriptRoot\..\FlipNotch.cs", [string]$Work = "$PSScriptRoot\..\dist\tests", [string]$Shots = '')
New-Item -ItemType Directory -Force $Work | Out-Null
$s = [IO.File]::ReadAllText((Resolve-Path $Source))
function Swap([string]$pattern, [string]$with) {
    if (-not [regex]::IsMatch($script:s, $pattern)) { throw "Test setup out of date, not found: $pattern" }
    $script:s = [regex]::Replace($script:s, $pattern, $with)
}
$dll = '\[DllImport\("[a-z0-9]+\.dll"[^\]]*\)\] static extern '
Swap ($dll + 'bool EnumDisplayMonitors\([^;]*;') 'static bool EnumDisplayMonitors(IntPtr a, IntPtr b, EnumProc cb, IntPtr d) { return cb((IntPtr)1, a, a, a); }'
Swap ($dll + 'bool GetNumberOfPhysicalMonitorsFromHMONITOR\([^;]*;') 'static bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr h, out uint n) { n = 1; return true; }'
Swap ($dll + 'bool GetPhysicalMonitorsFromHMONITOR\([^;]*;') 'static bool GetPhysicalMonitorsFromHMONITOR(IntPtr h, uint n, PM[] a) { a[0].d = "Fake"; return true; }'
Swap ($dll + 'bool GetVCPFeatureAndVCPFeatureReply\([^;]*;') 'static bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte c, IntPtr t, out uint v, out uint m) { return Fake.Get(c, out v, out m); }'
Swap ($dll + 'bool SetVCPFeature\([^;]*;') 'static bool SetVCPFeature(IntPtr h, byte c, uint v) { return Fake.Set(c, v); }'
Swap ($dll + 'bool GetCapabilitiesStringLength\([^;]*;') 'static bool GetCapabilitiesStringLength(IntPtr h, out uint n) { n = 500; return true; }'
Swap ($dll + 'bool CapabilitiesRequestAndCapabilitiesReply\([^;]*;') 'static bool CapabilitiesRequestAndCapabilitiesReply(IntPtr h, StringBuilder s, uint n) { return Fake.Caps(s); }'
Swap ($dll + 'bool DestroyPhysicalMonitors\([^;]*;') 'static bool DestroyPhysicalMonitors(uint n, PM[] a) { return true; }'
Swap ($dll + 'short GetAsyncKeyState\([^;]*;') 'static short GetAsyncKeyState(int vk) { return Fake.Key(vk); }'
Swap ($dll + 'bool RegisterHotKey\([^;]*;') 'static bool RegisterHotKey(IntPtr h, int i, uint m, uint v) { return true; }'
Swap ($dll + 'bool UpdateLayeredWindow\([^;]*;') 'static bool UpdateLayeredWindow(IntPtr h, IntPtr d, ref PT p, ref SZ s, IntPtr m, ref PT q, int k, ref BLEND b, int f) { return true; }'
Swap 'Cursor\.Position' 'Fake.Cursor'
Swap 'DateTime\.Now' 'Fake.Now'
Swap 'SpecialFolder\.ApplicationData\), "\w+"' 'SpecialFolder.ApplicationData), "FNTest" + Fake.Id'
[IO.File]::WriteAllText("$Work\Patched.cs", $s)
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /optimize /main:Tests "/out:$Work\Tests.exe" "$Work\Patched.cs" "$PSScriptRoot\Tests.cs"
if ($LASTEXITCODE) { exit 1 }
if ($Shots) { & "$Work\Tests.exe" shots $Shots; exit $LASTEXITCODE }
$names = 'night','night-asleep','night-dark','scale','first-run','first-run-silent','typing','switch','switch-fail','close-mid-switch','slow-monitor','inputs','weak-cable','lazy-monitor','odd-inputs','blocked-cable'
$run = foreach ($t in $names) {
    $p = Start-Process "$Work\Tests.exe" $t -PassThru -NoNewWindow -RedirectStandardOutput "$Work\$t.txt" -RedirectStandardError "$Work\$t.err"
    $null = $p.Handle   # without this PowerShell loses the exit code
    @{ t = $t; p = $p }
}
$failed = 0
foreach ($r in $run) {
    if (-not $r.p.WaitForExit(30000)) { $r.p.Kill(); "FAIL  $($r.t): timed out"; $failed++; continue }
    Get-Content "$Work\$($r.t).txt"
    if ($r.p.ExitCode -ne 0) { $failed++; "      ^ $($r.t) failed (exit $($r.p.ExitCode))" }
}
if ($failed) { "$failed scenario(s) FAILED"; exit 1 } else { 'All scenarios passed' }
