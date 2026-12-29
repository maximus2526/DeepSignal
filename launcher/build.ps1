# Builds DeepSignalLauncher.exe with the C# compiler that every Windows 10 and 11 already has.
#   powershell -ExecutionPolicy Bypass -File build.ps1
#   -Repository owner/name   another source of versions than the one in source.txt
#   -Test                    a test build with extra switches (see src/Test.cs); do not give it to people
#   -Out folder              where to put the exe (default: bin beside this script)
param([string]$Repository, [switch]$Test, [string]$Out)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$net = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path "$net\csc.exe")) { $net = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
if (-not (Test-Path "$net\csc.exe")) { throw '.NET Framework 4 was not found' }
if (-not $Out) { $Out = Join-Path $here 'bin' }
New-Item -ItemType Directory -Force $Out | Out-Null

$source = Join-Path $here 'source.txt'
$temp = $null
if ($Repository) {
    if ($Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Repository must look like owner/name' }
    $temp = Join-Path ([IO.Path]::GetTempPath()) ('ds-source-' + [Guid]::NewGuid().ToString('N') + '.txt')
    [IO.File]::WriteAllText($temp, $Repository)
    $source = $temp
}
$exe = Join-Path $Out $(if ($Test) { 'DeepSignalLauncher.Test.exe' } else { 'DeepSignalLauncher.exe' })
$options = @('/nologo', '/noconfig', '/target:winexe', '/platform:anycpu', '/optimize+', '/unsafe', '/warn:4', '/codepage:65001', "/out:$exe",
    "/win32icon:$here\assets\icon.ico", "/win32manifest:$here\app.manifest", "/lib:$net,$net\WPF", "/resource:$source,source.txt", "/resource:$here\src\Window.xaml,Window.xaml")
foreach ($a in 'background.jpg', 'logo_uk.png', 'logo_en.png', 'icon.ico') { $options += "/resource:$here\assets\$a,$a" }
foreach ($r in 'System', 'System.Core', 'System.Xml', 'System.Xaml', 'System.Web.Extensions', 'System.IO.Compression', 'System.IO.Compression.FileSystem', 'WindowsBase', 'PresentationCore', 'PresentationFramework') { $options += "/reference:$r.dll" }
if ($Test) { $options += '/define:TEST' }
foreach ($f in Get-ChildItem (Join-Path $here 'src') -Filter *.cs) { $options += $f.FullName }
try { & "$net\csc.exe" $options; if ($LASTEXITCODE -ne 0) { throw 'The build failed' } }
finally { if ($temp) { Remove-Item -Force $temp } }
$file = Get-Item $exe
'{0}  {1:N0} KB  SHA-256 {2}' -f $file.FullName, ($file.Length / 1KB), (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
