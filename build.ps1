<#
.SYNOPSIS
    Compiles AntigravityQuotaWidget.cs into a standalone native Windows WPF executable
    using the built-in .NET Framework 4.x C# compiler (no Visual Studio or SDK required).
#>
param(
    [switch]$SmokeTest
)

$ErrorActionPreference = 'Stop'

$fx  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wpf = "$fx\WPF"
$dir = $PSScriptRoot
$csc = "$fx\csc.exe"

if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc (.NET Framework 4.x 64-bit is required)."
}

# Close any running instance gracefully so the executable is unlocked
$procs = Get-Process -Name 'AntigravityQuotaWidget' -ErrorAction SilentlyContinue
foreach ($p in $procs) {
    [void]$p.CloseMainWindow()
    if (-not $p.WaitForExit(3000)) {
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 300
    }
    Write-Host "Stopped running AntigravityQuotaWidget (PID $($p.Id))."
}

$cscArgs = @(
    '/nologo',
    '/optimize+',
    '/target:winexe',
    "/out:$dir\AntigravityQuotaWidget.exe",
    "/r:$wpf\PresentationFramework.dll",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\WindowsBase.dll",
    "/r:$fx\System.Xaml.dll",
    "/r:$fx\System.Xml.dll",
    "/r:$fx\System.Web.Extensions.dll"
)

if (Test-Path "$dir\quota-widget.ico") {
    $cscArgs += "/win32icon:$dir\quota-widget.ico"
}

$cscArgs += "$dir\AntigravityQuotaWidget.cs"

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE."
}

$exe = Get-Item "$dir\AntigravityQuotaWidget.exe"
Write-Host "Built: $($exe.FullName) ($([math]::Round($exe.Length / 1KB, 1)) KB)"

if ($SmokeTest) {
    $proc = Start-Process -FilePath $exe.FullName -ArgumentList '--smoke-test' -Wait -PassThru
    $logPath = "$dir\smoketest.log"
    if (Test-Path $logPath) {
        Get-Content $logPath
        Remove-Item $logPath -Force -ErrorAction SilentlyContinue
    }
    if ($proc.ExitCode -ne 0) {
        throw "Smoke test failed with exit code $($proc.ExitCode)."
    }
}
