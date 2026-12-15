param([Parameter(Mandatory=$true)][string]$Plan)
$ErrorActionPreference='Stop'
$job=Split-Path -Parent $Plan
$previous=$null; $new=$null; $old=$null
$installer=$null; $swap=$null
function Get-PFlowDownload([string]$Page) {
    if ($Page -cmatch '\Ahttps://github\.com/PESHian/pFlow/releases/tag/(?!\.{1,2}\z)[A-Za-z0-9._-]+\z') {
        $start=[Diagnostics.ProcessStartInfo]::new($Page)
        $start.UseShellExecute=$true
        return $start
    }
}

function Show-PFlowRecovery([string]$Page) {
    Add-Type -AssemblyName System.Windows.Forms
    [Windows.Forms.Application]::EnableVisualStyles()
    $form=[Windows.Forms.Form]::new()
    $form.Text='pFlow'; $form.AutoSize=$true; $form.AutoSizeMode='GrowAndShrink'
    $form.StartPosition='CenterScreen'; $form.FormBorderStyle='FixedDialog'
    $form.MaximizeBox=$false; $form.MinimizeBox=$false
    $body=[Windows.Forms.FlowLayoutPanel]::new()
    $body.AutoSize=$true; $body.FlowDirection='TopDown'; $body.WrapContents=$false
    $body.Padding=[Windows.Forms.Padding]::new(18)
    $text=[Windows.Forms.Label]::new()
    $text.AutoSize=$true; $text.MaximumSize=[Drawing.Size]::new(410,0)
    $text.Text='The update did not finish, and pFlow has to be installed again. Your settings and History are still on this PC.'
    $body.Controls.Add($text)
    $buttons=[Windows.Forms.FlowLayoutPanel]::new()
    $buttons.Margin=[Windows.Forms.Padding]::new(3,12,3,3)
    $buttons.AutoSize=$true; $buttons.WrapContents=$false
    $start=Get-PFlowDownload $Page
    if ($start) {
        $open=[Windows.Forms.Button]::new()
        $open.AutoSize=$true; $open.Text='Open the download page'; $open.DialogResult='OK'
        $buttons.Controls.Add($open)
    }
    $close=[Windows.Forms.Button]::new()
    $close.AutoSize=$true; $close.Text='Close'; $close.DialogResult='Cancel'
    $buttons.Controls.Add($close)
    foreach ($button in $buttons.Controls) { $button.Padding=[Windows.Forms.Padding]::new(8,3,8,3) }
    $form.CancelButton=$close
    $body.Controls.Add($buttons); $form.Controls.Add($body)
    try {
        if ($form.ShowDialog() -eq 'OK' -and $start) {
            $null=[Diagnostics.Process]::Start($start)
        }
    } finally { $form.Dispose() }
}
try {
    # Self-contained .NET DLLs beside pFlow.exe break Windows PowerShell's compiler.
    Set-Location -LiteralPath $job
    [Environment]::CurrentDirectory=$job
    $data=Get-Content -LiteralPath $Plan -Raw | ConvertFrom-Json
    $expected=Join-Path $env:LOCALAPPDATA 'Programs\pFlow'
    if([IO.Path]::GetFullPath($data.destination) -ne $expected){throw 'Unexpected update destination.'}
    . "$PSScriptRoot\WindowsArchitecture.ps1"
    $installer=Enter-PFlowLock Installer
    if (!$installer) { Set-Content (Join-Path $job 'busy') 'busy'; exit 1 }
    Assert-PFlowArchitecture $data.package
    $v=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $data.package 'pFlow.exe'))
    if("$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart)" -ne $data.version){throw 'The new application version does not match.'}
    $files=Get-Content -LiteralPath (Join-Path $data.package 'package-hashes.json') -Raw | ConvertFrom-Json
    foreach($file in $files){if((Get-PFlowFileSha256 (Join-Path $data.package $file.path)) -ne $file.sha256){throw 'The staged update is damaged.'}}
    $old=Get-Process -Id $data.processId -ErrorAction Stop
    if($old.StartTime.ToUniversalTime().Ticks -ne $data.startedTicks -or [PFlowNativeSystemInfo]::ProcessPath($old.Id) -ne (Join-Path $expected 'pFlow.exe')){throw 'The running application changed.'}
    $null=$old.Handle
    $models=Join-Path $expected 'models'
    $carry=Join-Path $models 'ggml-base-q5_1.bin'
    if (!(Test-Path -LiteralPath $carry)) { $carry=Join-Path $models 'ggml-small.bin' }
    $target=Join-Path $data.package 'models'
    New-Item -ItemType Directory -Path $target | Out-Null
    Copy-Item -LiteralPath $carry -Destination $target
    # Installer already excludes another update. Wait for startup maintenance to yield.
    $swap=Enter-PFlowLock Swap 30000
    if (!$swap) { throw 'The update installer was not ready.' }
    Set-Content -LiteralPath (Join-Path $job 'ready') -Value 'ready'
    $deadline=[DateTime]::UtcNow.AddMinutes(2)
    while(!$old.WaitForExit(200)) {
        if((Test-Path (Join-Path $job 'cancel')) -or [DateTime]::UtcNow -gt $deadline){throw 'The update was canceled before shutdown.'}
    }
    if(Test-Path (Join-Path $job 'cancel')){throw 'The update was canceled.'}
    & "$PSScriptRoot\install-windows.ps1" -Source $data.package -Swapped ([ref]$previous)
    $new=Start-Process -FilePath (Join-Path $expected 'pFlow.exe') -PassThru
    if($new.WaitForExit(2000)){throw 'The updated application exited during startup.'}
    Set-Content -LiteralPath (Join-Path $job 'result') -Value 'installed'
    Remove-Item -LiteralPath (Join-Path $job 'update.zip'),$data.package -Recurse -Force -ErrorAction SilentlyContinue
} catch {
    ($_ | Out-String) | Set-Content -LiteralPath (Join-Path $job 'error.txt') -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $job 'result') -Value 'Update failed. The previous application folder was kept.'
    if ($old -and $old.HasExited -and (!$new -or $new.HasExited)) {
        $exe=Join-Path $expected 'pFlow.exe'
        $active=Get-Process pFlow -ErrorAction SilentlyContinue | Where-Object {[PFlowNativeSystemInfo]::ProcessPath($_.Id) -eq $exe}
        if (!$active) {
            try {
                if ($previous) {
                    Move-PFlowDirectory $expected ($expected+'.failed-'+[Guid]::NewGuid().ToString('N'))
                    Move-PFlowDirectory $previous $expected
                    $previous=$null
                }
                $restart=Start-Process -FilePath $exe -ArgumentList '--update-failed' -PassThru
                if (!$restart.WaitForExit(2000)) { exit 1 }
            } catch { }
            # Let Setup run while the recovery window is still open.
            $swap.ReleaseMutex(); $swap.Dispose(); $swap=$null
            $installer.ReleaseMutex(); $installer.Dispose(); $installer=$null
            if (!$previous -and (Test-Path -LiteralPath $exe)) {
                Add-Type -AssemblyName System.Windows.Forms
                $null=[Windows.Forms.MessageBox]::Show('The update did not finish. Open pFlow from the Start menu. You can try the update again.', 'pFlow')
            } else { Show-PFlowRecovery $env:PFLOW_RELEASE_PAGE }
        }
    }
    exit 1
} finally {
    if ($swap) { $swap.ReleaseMutex(); $swap.Dispose() }
    if ($installer) { $installer.ReleaseMutex(); $installer.Dispose() }
}
