param([Parameter(Mandatory=$true)][ValidateSet('arm64','x64','x86')][string]$Architecture)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$rid="win-$Architecture"
. "$PSScriptRoot\WindowsArchitecture.ps1"
if($Architecture -ne (Get-PFlowArchitecture)){Write-Output "NOT RUN: native $Architecture update process fixture requires native $Architecture Windows; package and emulated UI checks still run.";return}
$fixture=Join-Path $env:RUNNER_TEMP ('pflow update fictional '+[Guid]::NewGuid().ToString('N'))
$originalLocal=$env:LOCALAPPDATA;$originalRoaming=$env:APPDATA
$passed=0
function Check([bool]$value,[string]$name){if(!$value){throw "FAIL: $name"};$script:passed++;Write-Output "PASS: $name"}
function Wait-File([string]$path){$until=[DateTime]::UtcNow.AddSeconds(45);while(!(Test-Path $path) -and [DateTime]::UtcNow -lt $until){Start-Sleep -Milliseconds 100};if(!(Test-Path $path)){throw "Missing fixture signal: $(Split-Path $path -Leaf)"}}
try {
    # The old fixture only knows how to run. Add the installer check to its private build.
    $stub=Join-Path $fixture 'UpdaterApp'
    New-Item -ItemType Directory -Path $stub -Force | Out-Null
    Copy-Item "$root\fixtures\UpdaterApp\*.cs","$root\fixtures\UpdaterApp\*.csproj" $stub
    $entry=Get-Content "$stub\Program.cs" -Raw
    $mode=@'
if (args is ["--keep-listeners","update"]) {
    var models = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory,"models"));
    return models.Length == 1 && File.ReadAllText(models[0]) == "Fictional Base." ? 0 : 1;
}
'@
    if (!$entry.Contains('string version =')) { throw 'Updater fixture changed' }
    $entry.Replace('string version =',$mode+[Environment]::NewLine+"string version =") | Set-Content "$stub\Program.cs"
    foreach($version in @('0.1.10','0.1.11')){
        dotnet publish $stub -c Release -r $rid --self-contained true -p:RuntimeFrameworkVersion=10.0.13 -p:Version=$version -o "$fixture\binaries\$version" > "$root\dist\stub-$version-$Architecture.log"
        if($LASTEXITCODE){throw 'Could not build the controlled updater fixture.'}
    }
    foreach($scenario in @('success','legacy-cwd','cancel','corrupt','startup-failure','held-failure')) {
        $case=Join-Path $fixture $scenario
        $env:LOCALAPPDATA=Join-Path $case 'Local';$env:APPDATA=Join-Path $case 'Roaming'
        $env:PFLOW_UPDATER_TEST_STARTED=Join-Path $case 'started-';$env:PFLOW_UPDATER_TEST_STOP=Join-Path $case 'stop-'
        $env:PFLOW_UPDATER_TEST_FAIL=if($scenario -in 'startup-failure','held-failure'){'0.1.11'}else{''}
        $installed=Join-Path $env:LOCALAPPDATA 'Programs\pFlow'
        New-Item -ItemType Directory -Force $installed | Out-Null
        Copy-Item "$fixture\binaries\0.1.10\*" $installed -Recurse
        New-Item -ItemType Directory -Force "$installed\models","$env:LOCALAPPDATA\pFlow" | Out-Null
        [IO.File]::WriteAllText("$installed\models\ggml-base-q5_1.bin",'Fictional Base.')
        [IO.File]::WriteAllText("$installed\models\fictional-model.txt",'Private fictional model marker.')
        [IO.File]::WriteAllText("$env:LOCALAPPDATA\pFlow\history.json",'["Fictional dictation."]')
        $history=(Get-FileHash "$env:LOCALAPPDATA\pFlow\history.json").Hash
        $job=Join-Path $case 'job';$package=Join-Path $job 'package'
        New-Item -ItemType Directory -Force $package | Out-Null
        Copy-Item "$fixture\binaries\0.1.11\*" $package -Recurse
        Copy-Item "$root\dist\$rid\engine" $package -Recurse
        $manifest=@(Get-ChildItem $package -Recurse -File | ForEach-Object { @{path=$_.FullName.Substring($package.Length+1).Replace('\','/');sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })
        $manifest | ConvertTo-Json | Set-Content "$package\package-hashes.json" -Encoding UTF8
        if($scenario -eq 'corrupt'){Add-Content "$package\pFlow.dll" 'fictional damage'}
        Copy-Item "$PSScriptRoot\update-install.ps1","$PSScriptRoot\install-windows.ps1","$PSScriptRoot\WindowsArchitecture.ps1" $job
        if ($scenario -eq 'held-failure') {
            # Hold the failed copy in place. Record which dialog would open without showing UI on CI.
            $script=Get-Content "$job\update-install.ps1" -Raw
            $script=$script.Replace('Move-PFlowDirectory $expected (', '$held=[IO.File]::OpenRead("$expected\pFlow.dll"); Move-PFlowDirectory $expected (')
            $script=$script.Replace('Show-PFlowRecovery $env:PFLOW_RELEASE_PAGE','Set-Content "$job\reinstall" yes')
            $script=$script -replace '(?m)^\s*\$null=\[Windows.Forms.MessageBox\]::Show\(.*$', 'Set-Content "$$job\startMenu" yes'
            Set-Content "$job\update-install.ps1" $script -Encoding UTF8
        }
        $old=Start-Process "$installed\pFlow.exe" -PassThru
        Wait-File ($env:PFLOW_UPDATER_TEST_STARTED+'0.1.10')
        @{package=$package;destination=$installed;version='0.1.11';processId=$old.Id;startedTicks=$old.StartTime.ToUniversalTime().Ticks}|ConvertTo-Json|Set-Content "$job\plan.json" -Encoding UTF8
        if($scenario -eq 'legacy-cwd') {
            # The released 0.1.13 app inherited this folder, where System.dll is a
            # .NET forwarder rather than Windows PowerShell's framework assembly.
            $executable="$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
            $arguments='-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "'+$job+'\update-install.ps1" -Plan "'+$job+'\plan.json"'
        } else {
            $executable="$root\dist\checks-$Architecture\PFlow.WindowsTests.exe"
            $arguments='--update-helper "'+$job+'\plan.json"'
        }
        $cleanup=if($scenario -eq 'success'){Enter-PFlowLock Swap}
        $helper=Start-Process $executable -ArgumentList $arguments -WorkingDirectory $installed -PassThru -RedirectStandardError "$job\stderr.txt" -RedirectStandardOutput "$job\stdout.txt"
        $null=$helper.Handle  # Windows PowerShell 5.1 needs the handle before exit to read ExitCode.
        try {
            if ($cleanup) {
                Wait-File "$package\models\ggml-base-q5_1.bin"
                Start-Sleep -Milliseconds 500
                Check (!$helper.HasExited -and !(Test-Path "$job\busy") -and !(Test-Path "$job\ready")) 'update waits for cleanup without reporting an installer'
                $cleanup.ReleaseMutex();$cleanup.Dispose();$cleanup=$null
            }
            if($scenario -eq 'corrupt') {
                Check ($helper.WaitForExit(45000) -and $helper.ExitCode -ne 0 -and !$old.HasExited) 'damaged staged file keeps original process running'
            } else {
                Wait-File "$job\ready"
                Check (!$old.HasExited) "$scenario waits for graceful application exit"
                if($scenario -eq 'cancel'){Set-Content "$job\cancel" 'cancel'}
                else {Set-Content ($env:PFLOW_UPDATER_TEST_STOP+'0.1.10') 'stop';Check ($old.WaitForExit(10000)) "$scenario old application exits normally"}
                Check ($helper.WaitForExit(45000)) "$scenario helper finishes without killing any process"
                if($scenario -in @('success','legacy-cwd')) {
                    Check ($helper.ExitCode -eq 0) 'verified update installed and restarted'
                    Wait-File ($env:PFLOW_UPDATER_TEST_STARTED+'0.1.11')
                    Check ([Diagnostics.FileVersionInfo]::GetVersionInfo("$installed\pFlow.exe").FileBuildPart -eq 11) 'new application version installed'
                } elseif($scenario -eq 'cancel') {
                    Check ($helper.ExitCode -ne 0 -and !$old.HasExited) 'cancel keeps original application alive'
                } elseif($scenario -eq 'held-failure') {
                    Check ($helper.ExitCode -ne 0 -and (Get-Item "$installed\pFlow.exe").VersionInfo.FileBuildPart -eq 11) 'failed new copy still in place'
                    Check ((Test-Path "$job\reinstall") -and !(Test-Path "$job\startMenu")) 'reinstall required, not Start menu'
                } else {
                    Check ($helper.ExitCode -ne 0) 'failed new startup reported'
                    Check ([Diagnostics.FileVersionInfo]::GetVersionInfo("$installed\pFlow.exe").FileBuildPart -eq 10) 'failed new startup restores previous application'
                    $until=[DateTime]::UtcNow.AddSeconds(10)
                    do {Start-Sleep -Milliseconds 100;$restored=Get-Process pFlow -ErrorAction SilentlyContinue | Where-Object {try{$_.Path -eq "$installed\pFlow.exe"}catch{$false}}}while(!$restored -and [DateTime]::UtcNow -lt $until)
                    Check ([bool]$restored) 'previous application relaunched after rollback'
                }
            }
            Check ((Get-FileHash "$env:LOCALAPPDATA\pFlow\history.json").Hash -eq $history) "$scenario keeps private fictional history"
            Check ([IO.File]::ReadAllText("$installed\models\ggml-base-q5_1.bin") -eq 'Fictional Base.') "$scenario keeps Base"
            $original=if($scenario -in 'success','legacy-cwd','held-failure'){(Get-ChildItem "$installed.previous-*" -Directory).FullName}else{$installed}
            Check ([IO.File]::ReadAllText("$original\models\fictional-model.txt") -eq 'Private fictional model marker.') "$scenario keeps existing model bytes"
        } catch {
            if(Test-Path "$job\error.txt"){Get-Content "$job\error.txt" -Tail 16}
            if(Test-Path "$job\stderr.txt"){Get-Content "$job\stderr.txt" -Tail 12}
            throw
        } finally {
            if ($cleanup) { $cleanup.ReleaseMutex();$cleanup.Dispose() }
            foreach($v in @('0.1.10','0.1.11')){Set-Content ($env:PFLOW_UPDATER_TEST_STOP+$v) 'stop'}
            $running=Get-Process pFlow -ErrorAction SilentlyContinue|Where-Object{try{$_.Path -eq "$installed\pFlow.exe"}catch{$false}}
            foreach($process in $running){if(!$process.WaitForExit(5000)){throw 'Owned test fixture did not stop; no process was killed.'}}
            $helper.Dispose();$old.Dispose()
        }
    }
    Write-Output "$passed controlled updater process/filesystem checks passed ($rid). No microphone or user clipboard was used."
} finally {
    $env:LOCALAPPDATA=$originalLocal;$env:APPDATA=$originalRoaming
    Remove-Item Env:PFLOW_UPDATER_TEST_STARTED,Env:PFLOW_UPDATER_TEST_STOP,Env:PFLOW_UPDATER_TEST_FAIL -ErrorAction SilentlyContinue
    if(Test-Path $fixture){Remove-Item $fixture -Recurse -Force}
}
