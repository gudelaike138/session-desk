$ErrorActionPreference='Stop'
$folder=Join-Path ([System.IO.Path]::GetTempPath()) ('SessionDeskTest-'+[guid]::NewGuid())
New-Item -ItemType Directory -Path $folder | Out-Null
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    python .\tests\fixtures.py $folder
    if($LASTEXITCODE){throw 'Fixture creation failed'}
    $framework=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    $refs=@('System','System.Core','System.Data','System.Drawing','System.Web.Extensions','System.Windows.Forms','System.Xml','System.Xaml','WPF\PresentationCore','WPF\WindowsBase','WPF\PresentationFramework') | ForEach-Object { '/r:'+(Join-Path $framework "$_.dll") }
    $exe=Join-Path $folder 'Tests.exe'
    & "$framework\csc.exe" /nologo /target:exe /main:SessionDesk.Desk /platform:x64 /codepage:65001 /resource:Main.xaml,Main.xaml /resource:desk.ico,desk.ico "/out:$exe" @refs *.cs tests\Suite.cs
    if($LASTEXITCODE){throw 'Compilation failed'}
    & $exe $folder
    if($LASTEXITCODE){throw 'Tests failed'}
} finally {
    Pop-Location
    $resolved=(Resolve-Path -LiteralPath $folder).Path
    if((Split-Path $resolved -Parent) -eq [System.IO.Path]::GetTempPath().TrimEnd('\') -and (Split-Path $resolved -Leaf) -match '^SessionDeskTest-[a-f0-9-]{36}$'){
        Remove-Item -LiteralPath $resolved -Force -Recurse
    }
}
