# Builds Todo.exe with the C# compiler that ships inside Windows (.NET Framework 4.x). No installs needed.
# Close the running app first (the exe is locked while it runs).
$ErrorActionPreference = 'Stop'
$fw  = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"

if (-not (Test-Path "$PSScriptRoot\todo.ico")) { & "$PSScriptRoot\make-icon.ps1" }

& "$fw\csc.exe" /nologo /target:winexe /optimize+ `
    /out:"$PSScriptRoot\Todo.exe" `
    /win32icon:"$PSScriptRoot\todo.ico" `
    /r:"$wpf\PresentationFramework.dll" `
    /r:"$wpf\PresentationCore.dll" `
    /r:"$wpf\WindowsBase.dll" `
    /r:"$fw\System.Xaml.dll" `
    /resource:"$PSScriptRoot\ui.xaml,ui.xaml" `
    "$PSScriptRoot\Todo.cs"

if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "Built $PSScriptRoot\Todo.exe"
