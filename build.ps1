# Builds DripDisplay.exe with the C# compiler that ships with Windows. Nothing to install.
# DripDisplay-Setup.exe is the same file; under that name it installs itself.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src = Join-Path $root 'src'
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$exe = Join-Path $root 'DripDisplay.exe'
$ico = Join-Path $src 'app.ico'

if (-not (Test-Path $ico)) { & (Join-Path $root 'art\make-icon.ps1') }

# A running copy locks the file: ask it to quit first.
if (Test-Path $exe) {
    & $exe --quit
    for ($i = 0; $i -lt 40 -and (Get-Process DripDisplay -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 150 }
}

& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /unsafe /codepage:65001 "/out:$exe" `
    "/win32icon:$ico" "/win32manifest:$src\app.manifest" "/resource:$src\MainWindow.xaml,MainWindow.xaml" "/resource:$ico,app.ico" "/resource:$src\head.png,head.png" `
    "/r:$fw\WPF\PresentationCore.dll" "/r:$fw\WPF\PresentationFramework.dll" "/r:$fw\WPF\WindowsBase.dll" "/r:$fw\System.Xaml.dll" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll "$src\*.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Copy-Item $exe (Join-Path $root 'DripDisplay-Setup.exe') -Force
"Built $exe"
