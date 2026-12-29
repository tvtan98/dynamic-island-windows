# Builds DynamicIsland.exe with the C# compiler that ships with Windows. No SDK needed.
$ErrorActionPreference = 'Stop'
$fw  = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$gac = "$env:windir\Microsoft.NET\assembly\GAC_MSIL"
$md  = "$env:windir\System32\WinMetadata"
$src = Join-Path $PSScriptRoot 'src'
$out = Join-Path $PSScriptRoot 'DynamicIsland.exe'

$refs = @(
    "$fw\WPF\PresentationFramework.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll",
    "$fw\WPF\UIAutomationClient.dll", "$fw\WPF\UIAutomationTypes.dll", "$fw\System.Xaml.dll", "$fw\System.Core.dll", "$fw\System.Net.Http.dll", "$fw\System.Web.Extensions.dll", "$fw\System.Security.dll", "$fw\System.Windows.Forms.dll", "$fw\System.Drawing.dll", "$fw\System.Numerics.dll",
    "$md\Windows.Foundation.winmd", "$md\Windows.Media.winmd", "$md\Windows.Storage.winmd", "$md\Windows.Devices.winmd",
    "$md\Windows.UI.winmd", "$md\Windows.ApplicationModel.winmd", "$md\Windows.System.winmd", "$md\Windows.Graphics.winmd"
)
foreach ($n in 'System.Runtime', 'System.Runtime.InteropServices.WindowsRuntime', 'System.Numerics.Vectors', 'System.Runtime.WindowsRuntime') {
    $refs += (Get-ChildItem "$gac\$n" -Recurse -Filter "$n.dll" | Select-Object -First 1).FullName
}

$cscArgs = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001', "/out:$out",
    "/win32manifest:$src\app.manifest", "/resource:$src\Island.xaml,Island.xaml", "/resource:$src\Chat.xaml,Chat.xaml")
$cscArgs += $refs | ForEach-Object { "/reference:$_" }
$cscArgs += (Get-ChildItem $src -Filter *.cs).FullName
& "$fw\csc.exe" $cscArgs
if ($LASTEXITCODE -ne 0) { throw 'Build failed. If the exe is in use, exit Dynamic Island from the tray first.' }
Write-Host "OK: $out"
