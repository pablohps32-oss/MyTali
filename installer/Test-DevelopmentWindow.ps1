[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageRoot)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$package = (Resolve-Path -LiteralPath $PackageRoot).Path
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'ProductVersion.props') -Raw -Encoding UTF8)).Project.PropertyGroup.MyTaliVersion
$verifier = Join-Path $root 'tools/PackageVerifier/bin/Release/net10.0/PackageVerifier.dll'
$catalog = Join-Path $root 'dotnet/tests/Thalita.Tests/Fixtures/OriginalCatalog.json'
$executors = Join-Path $root 'validation/original-executors.json'
& dotnet $verifier --development $package $catalog $version $executors
if ($LASTEXITCODE -ne 0) { throw 'The development package failed verification.' }
$exe = Join-Path $package 'MyTali.exe'
$signature = Get-AuthenticodeSignature -LiteralPath $exe
if ($signature.Status -ne 'NotSigned') { throw "Expected an unsigned development program: $($signature.Status)" }

Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if (-not ('MyTaliWindowProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class MyTaliWindowProbe
{
    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(IntPtr left, IntPtr right);

    public static bool IsPerMonitorV2(IntPtr window)
    {
        return AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(window), new IntPtr(-4));
    }
}
'@
}

$process = Start-Process -FilePath $exe -WorkingDirectory $package -WindowStyle Hidden -PassThru
try {
    $window = [IntPtr]::Zero
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $process.Refresh()
        if ($process.HasExited) { throw "The development process exited with code $($process.ExitCode)." }
        $window = $process.MainWindowHandle
        if ($window -ne [IntPtr]::Zero -and $process.Responding) { break }
        Start-Sleep -Milliseconds 300
    } while ($timer.Elapsed.TotalSeconds -lt 30)
    if ($window -eq [IntPtr]::Zero -or !$process.Responding) {
        throw 'No responding main window was observed within 30 seconds.'
    }

    $dpi = [MyTaliWindowProbe]::GetDpiForWindow($window)
    $perMonitorV2 = [MyTaliWindowProbe]::IsPerMonitorV2($window)
    $automation = [System.Windows.Automation.AutomationElement]::FromHandle($window)
    $controls = [ordered]@{}
    $simulation = $null
    foreach ($id in @('ChkSimulation', 'BtnThemeToggle', 'BtnRefreshHw')) {
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        $element = $automation.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        $controls[$id] = ($null -ne $element -and -not [string]::IsNullOrWhiteSpace($element.Current.Name))
        if ($id -eq 'ChkSimulation' -and $null -ne $element) {
            $toggle = $null
            if ($element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$toggle)) {
                $simulation = [string]$toggle.Current.ToggleState
            }
        }
    }

    @{
        check = 'development-window-smoke'
        responding = $process.Responding
        mainWindowDetected = $true
        dpi = $dpi
        perMonitorV2 = $perMonitorV2
        accessibleControlNames = $controls
        simulationToggle = $simulation
        version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
        exeSha256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    } | ConvertTo-Json -Depth 4
    if (!$process.Responding -or $dpi -eq 0 -or !$perMonitorV2 -or
        $simulation -ne 'On' -or $controls.Values -contains $false) {
        throw 'Development window failed DPI, accessibility, responsiveness, or simulation checks.'
    }
} finally {
    if (!$process.HasExited) {
        [void]$process.CloseMainWindow()
        if (!$process.WaitForExit(3000)) { $process.Kill(); $process.WaitForExit() }
    }
    $process.Dispose()
}
