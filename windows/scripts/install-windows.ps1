param([Parameter(Mandatory=$true)][string]$Source, [string]$SharedModelDirectory, [switch]$DesktopShortcut, [ref]$Swapped)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\WindowsArchitecture.ps1"
Assert-PFlowArchitecture $Source
$destination = Join-Path $env:LOCALAPPDATA 'Programs\pFlow'
$running = Get-Process pFlow -ErrorAction SilentlyContinue | Where-Object { [PFlowNativeSystemInfo]::ProcessPath($_.Id) -eq "$destination\pFlow.exe" }
if ($running) { throw 'Quit pFlow before updating it. Your settings and History will be kept.' }
if (!(Test-Path "$Source\pFlow.exe") -or !(Test-Path "$Source\engine\whisper-cli.exe") -or !(Test-Path "$Source\engine\pflow-whisper.exe")) { throw 'The portable package is incomplete.' }
$swap = Enter-PFlowLock Swap
if (!$swap) { throw 'pFlow is already being installed. Wait for it to finish, then try again.' }
try {
function Test-PFlowLogin([ref]$note) {
    if (!$SharedModelDirectory -or $env:LOCALAPPDATA -ne [Environment]::GetFolderPath('LocalApplicationData')) { return $false }
    $desktop=[Environment]::GetFolderPath('Desktop')
    if (!$desktop -or !$env:APPDATA) { return $false }
    foreach ($path in "$cv\Uninstall\pFlow by Pesh","$desktop\pFlow by Pesh.lnk","$env:APPDATA\Microsoft\Windows\Start Menu\Programs\pFlow by Pesh.lnk") {
        if (Test-Path -LiteralPath $path) { return $false }
    }
    # An interrupted swap can leave the program folder missing.
    $parent=Split-Path $destination
    if ((Test-Path -LiteralPath $parent) -and (Get-ChildItem -LiteralPath $parent -Filter 'pFlow.*' -Force)) { return $false }
    $data=Join-Path $env:LOCALAPPDATA 'pFlow'
    $restore=Test-Path -LiteralPath "$data\login-on" -PathType Leaf
    if ($restore) {
        if ((Get-Item -LiteralPath $data -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
        $note.Value="$data\login-on"
    }
    if (!$restore -and (Test-Path -LiteralPath $data)) { return $false }
    if ((Test-Path -LiteralPath $runKey) -and $null -ne (Get-ItemProperty -LiteralPath $runKey).'pFlow by Pesh') { return $false }
    foreach ($key in "$cv\Explorer\StartupApproved\Run","$cv\Explorer\StartupApproved\Run32") {
        if (!(Test-Path -LiteralPath $key)) { continue }
        $state=(Get-ItemProperty -LiteralPath $key).'pFlow by Pesh'
        if ($null -ne $state -and !($restore -and $state -is [byte[]] -and $state[0] -in 2,6)) { return $false }
    }
    return $true
}
$cv="HKCU:\Software\Microsoft\Windows\CurrentVersion"
$runKey="$cv\Run"
$loginFailure="pFlow is installed. It could not set itself to open when you log in. You can turn that on in pFlow's Settings."
$loginNote=$null; $loginFailed=$false
try { $enableLogin=Test-PFlowLogin ([ref]$loginNote) } catch { $enableLogin=$false; $loginFailed=$true }
$staging = "$destination.new-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force (Split-Path $destination -Parent) | Out-Null
New-Item -ItemType Directory -Path $staging | Out-Null
$v = [Diagnostics.FileVersionInfo]::GetVersionInfo("$Source\pFlow.exe")
$machine = @{x86='i386';x64='amd64';arm64='arm64'}[(Get-PFlowArchitecture)]
$marker = "$staging\staging-version.txt"
[IO.File]::WriteAllText($marker, "$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart)|$machine")
Get-ChildItem -LiteralPath $Source -Force | Copy-Item -Destination $staging -Recurse -Force
if ($SharedModelDirectory) {
    $model = Join-Path $SharedModelDirectory 'ggml-small.bin'
    if ((Get-Item -LiteralPath $model).Length -ne 487601967 -or (Get-PFlowFileSha256 $model) -ne '1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b') {
        throw 'The speech model is incomplete or damaged. Your installed app was not changed.'
    }
    New-Item -ItemType Directory -Force "$staging\models" | Out-Null
    Copy-Item -LiteralPath $model -Destination "$staging\models\ggml-small.bin"
    # The small live-words model (PFlow.Core LiveSpeechModel). Without it live words run on the main model.
    $live = Join-Path $SharedModelDirectory 'ggml-base-q5_1.bin'
    if (Test-Path -LiteralPath $live) {
        if ((Get-Item -LiteralPath $live).Length -ne 59707625 -or (Get-PFlowFileSha256 $live) -ne '422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898') {
            throw 'The live speech model is incomplete or damaged. Your installed app was not changed.'
        }
        Copy-Item -LiteralPath $live -Destination "$staging\models\ggml-base-q5_1.bin"
    }
    if (Test-Path -LiteralPath "$staging\parakeet-engine\pflow-parakeet.exe") {
        $parakeet = Join-Path $SharedModelDirectory 'parakeet-v3-int8'
        if (Test-Path -LiteralPath $parakeet) { Copy-Item -LiteralPath $parakeet -Destination "$staging\models\parakeet-v3-int8" -Recurse }
    }
}
[IO.File]::Delete($marker)
$previous = $null
try {
    if (Test-Path $destination) {
        $previous = "$destination.previous-$([Guid]::NewGuid().ToString('N'))"
        $leaf = [IO.Path]::GetFileName($previous)
        [IO.File]::WriteAllText("$staging\previous-install.txt", $leaf)
        $record = "$destination.rollback"
        $temp = "$record-$([Guid]::NewGuid().ToString('N'))"
        [IO.File]::WriteAllText($temp, $leaf)
        if ([IO.File]::Exists($record)) { [IO.File]::Replace($temp,$record,[NullString]::Value) }
        else { [IO.File]::Move($temp,$record) }
        Move-PFlowDirectory $destination $previous
    }
    Move-PFlowDirectory $staging $destination
    if ($Swapped) { $Swapped.Value = $previous }
} catch {
    if ($previous -and !(Test-Path $destination) -and (Test-Path $previous)) { Move-PFlowDirectory $previous $destination }
    throw
}
$shell = New-Object -ComObject WScript.Shell
$startMenu = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs"
New-Item -ItemType Directory -Force $startMenu | Out-Null
$link = $shell.CreateShortcut("$startMenu\pFlow by Pesh.lnk")
$link.IconLocation = "$destination\pFlow.exe,0"; $link.TargetPath = "$destination\pFlow.exe"; $link.WorkingDirectory = $destination; $link.Save()
if ($DesktopShortcut) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    $onDesktop = $shell.CreateShortcut("$desktop\pFlow by Pesh.lnk")
    $onDesktop.IconLocation = "$destination\pFlow.exe,0"; $onDesktop.TargetPath = "$destination\pFlow.exe"; $onDesktop.WorkingDirectory = $destination; $onDesktop.Save()
}
Write-Output "Installed $destination\pFlow.exe"

if (-not ('PFlowShellIconRefresh' -as [type])) { Add-Type @'
using System;using System.Runtime.InteropServices;
public static class PFlowShellIconRefresh { [DllImport("shell32.dll")] public static extern void SHChangeNotify(uint change,uint flags,IntPtr first,IntPtr second); }
'@
}
[PFlowShellIconRefresh]::SHChangeNotify(0x08000000,0,[IntPtr]::Zero,[IntPtr]::Zero)
if ($loginNote) {
    try { Remove-Item -LiteralPath $loginNote -ErrorAction Stop }
    catch { $enableLogin=$false; $loginFailed=$true }
}
if ($enableLogin) {
    try {
        if (!(Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey -ItemType Directory | Out-Null }
        New-ItemProperty -LiteralPath $runKey -Name 'pFlow by Pesh' -PropertyType String -Value ('"' + $destination + '\pFlow.exe"') | Out-Null
    } catch { $loginFailed=$true }
}
if ($loginFailed) { Write-Output $loginFailure }
} finally { $swap.ReleaseMutex(); $swap.Dispose() }
