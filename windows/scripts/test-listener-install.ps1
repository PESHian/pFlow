# Exercise the real carry step without a registry, app launch or swap.
$ErrorActionPreference='Stop'
$helper=Get-Content -Raw "$PSScriptRoot/update-install.ps1"
$first=$helper.IndexOf('    $models=Join-Path')
$end=$helper.IndexOf('    # Installer already')
if($first -lt 0 -or $end -lt $first){throw 'Update carry step missing'}
$carry=[scriptblock]::Create($helper.Substring($first,$end-$first))
$script=Get-Content -Raw "$PSScriptRoot/install-windows.ps1"
$check=$script.IndexOf('--keep-listeners')
if($check -lt $script.IndexOf('Copy-Item -Destination $staging') -or $check -gt $script.IndexOf('Move-PFlowDirectory $destination $previous')){throw 'Listener check must precede the swap'}
$setup=$script.IndexOf('if ($SharedModelDirectory) {')
$done=$script.IndexOf('[IO.File]::Delete($marker)')
if($setup -lt 0 -or $done -le $check -or $done -gt $script.IndexOf('Move-PFlowDirectory $destination $previous')){throw 'Changed install order'}
$verify=[scriptblock]::Create($script.Substring($setup,$done-$setup))
function Start-Process($FilePath,$ArgumentList,[switch]$PassThru,[switch]$NoNewWindow) {
    if($FilePath -ne "$staging\pFlow.exe" -or ($ArgumentList -join ' ') -ne "--keep-listeners $expectedKind"){throw 'Wrong check'}
    # Simulate the staging path disappearing before cleanup. The original error must survive.
    if($code -eq 98){[IO.Directory]::Delete($staging,$true)}
    if($code -eq 99){throw 'Cannot start'}
    $process=[pscustomobject]@{ExitCode=$code;Handle=1}
    $process|Add-Member -MemberType ScriptMethod -Name WaitForExit -Value {$script:waited=$true}
    return $process
}
$root=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
try {
    $expected=Join-Path $root 'old'
    $source=New-Item -ItemType Directory -Path "$expected/models/parakeet-v3-int8" -Force
    Set-Content "$source/tokens.txt" 'tokens'
    Set-Content "$expected/models/other" 'unknown'
    foreach($file in 'ggml-small.bin','ggml-base-q5_1.bin'){
        $data=@{package=(Join-Path $root $file)}
        Set-Content "$expected/models/$file" $file
        & $carry
        $out=@(Get-ChildItem "$($data.package)/models" -Force)
        if($out.Count -ne 1 -or (Get-Content -LiteralPath $out[0].FullName) -ne $file){throw "Wrong carry for $file"}
        if(!(Test-Path "$source/tokens.txt") -or !(Test-Path "$expected/models/ggml-small.bin")){throw 'Changed rollback source'}
    }
    foreach($expectedKind in 'setup','update'){
        $SharedModelDirectory=if($expectedKind -eq 'setup'){"$expected/models"}
        $other="pFlow couldn't keep your listeners. Your installed app was not changed. Restart your PC and run Setup again."
        $sibling=New-Item -ItemType Directory -Path (Join-Path $root "$expectedKind-other")
        foreach($code in 0,1,2,3,-1,98,99) {
            $staging=Join-Path $root "$expectedKind-$code"
            New-Item -ItemType Directory -Path $staging | Out-Null
            Set-Content -LiteralPath "$staging/pFlow.exe" 'fixture'
            $script:waited=$false
            $message=$null
            try { & $verify } catch { $message=$_.Exception.Message }
            $want=switch($code) {
                0 { $null }
                1 { 'The speech model is incomplete or damaged. Your installed app was not changed.' }
                3 { "pFlow couldn't keep your listeners. Free up space and run Setup again." }
                default { $other }
            }
            if($message -cne $want -or $script:waited -ne ($code -ne 99)){throw "Wrong pre-swap result $expectedKind $code ($message)"}
            if((Test-Path -LiteralPath $staging) -ne ($code -eq 0) -or !(Test-Path -LiteralPath $sibling.FullName)){throw "Wrong staging cleanup $expectedKind $code"}
            if(!$code -and $SharedModelDirectory -and (@(Get-ChildItem "$staging/models" -Force).Count -ne 1 -or !(Test-Path "$staging/models/ggml-base-q5_1.bin"))){throw 'Setup must stage only Base'}
        }
    }
    Write-Output 'PASS: update carries only Base, or Small alone on a legacy install'
} finally { Remove-Item -LiteralPath $root -Recurse -Force }
