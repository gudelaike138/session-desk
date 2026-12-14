param([string]$Destination = (Join-Path $PSScriptRoot 'bin'))
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$refs = @('System','System.Core','System.Data','System.Drawing','System.Web.Extensions','System.Windows.Forms','System.Xml','System.Xaml','WPF\PresentationCore','WPF\WindowsBase','WPF\PresentationFramework') | ForEach-Object { '/r:' + (Join-Path $framework "$_.dll") }
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$outFile = Join-Path $Destination 'SessionDesk2.exe'
$sources = @(Get-ChildItem -Filter *.cs | ForEach-Object FullName)
& "$framework\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /codepage:65001 "/out:$outFile" /win32manifest:app.manifest /win32icon:desk.ico /resource:Main.xaml,Main.xaml /resource:desk.ico,desk.ico @refs @sources
if($LASTEXITCODE -ne 0){throw 'Compilation failed'}
Write-Output $outFile
} finally { Pop-Location }
