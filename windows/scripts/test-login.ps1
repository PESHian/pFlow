# Run the actual preflight and final write with private paths and a stand-in for HKCU.
$ErrorActionPreference='Stop'
$source=Get-Content -Raw "$PSScriptRoot/install-windows.ps1"
$setup=Get-Content -Raw "$PSScriptRoot/../PFlow.Setup/Program.cs"
if($source -cnotmatch '(?m)^\$loginFailure="([^"]+)"' -or !$setup.Contains('const string LoginFailure = "'+$Matches[1]+'";')){throw 'Setup and ZIP login warnings differ'}
$start=$source.IndexOf('function Test-PFlowLogin')
$end=$source.IndexOf('$staging =')
$finish=$source.IndexOf('if ($loginNote)')
$swap=$source.IndexOf('Move-PFlowDirectory $staging $destination')
if($start -lt 0 -or $end -le $start -or $swap -lt $end -or $finish -le $swap -or $finish -le $source.IndexOf('[PFlowShellIconRefresh]::SHChangeNotify')){throw 'Missing login decision before staging or write after installation'}
$body=$source.Substring($start,$end-$start)+$source.Substring($finish,$source.LastIndexOf('} finally { $swap')-$finish)
$body=$body.Replace("[Environment]::GetFolderPath('LocalApplicationData')",'$canonical').Replace("[Environment]::GetFolderPath('Desktop')",'$desktop')
$body=$body.Replace('HKCU:', '$hive')
if($body -match 'Registry|HKCU:'){throw 'Unexpected registry access'}
if($source.Substring($start,$end-$start).Contains('Write-Output $loginFailure')){throw 'Login success sentence before install'}
function Remove-LoginNote($LiteralPath) {
    if($case -eq 'locked note'){throw 'access denied'}
    Remove-Item -LiteralPath $LiteralPath -ErrorAction Stop
}
$body=$body.Replace('Remove-Item -LiteralPath $loginNote','Remove-LoginNote -LiteralPath $loginNote')
$install=[scriptblock]::Create($body)
function Get-ItemProperty($LiteralPath) {
    if(!(Test-Path -LiteralPath $LiteralPath)){throw 'missing key on read'}
    if($case -eq 'denied'){throw 'denied'}
    if($LiteralPath -like '*StartupApproved*'){return @{ 'pFlow by Pesh'=$approved }}
    if($LiteralPath -notlike '*CurrentVersion\Run'){throw 'unexpected key'}
    return @{ 'pFlow by Pesh'=$old }
}
function New-ItemProperty($LiteralPath,$Name,$Value,$PropertyType) {
    if($case -eq 'write denied'){throw 'denied'}
    if(!(Test-Path -LiteralPath $LiteralPath)){throw 'missing key on write'}
    $writes.Add("$LiteralPath|$Name|$Value|$PropertyType")
}
$root=Join-Path ([IO.Path]::GetTempPath()) ('pflow login '+[guid]::NewGuid())
$local=$env:LOCALAPPDATA;$roaming=$env:APPDATA
try {
  foreach($case in 'fresh','no run key','linked data','locked note','update','redirected','installed','old profile','kept on','kept approved','kept disabled','kept off','installed with marker','registration','shortcut','desktop','rollback','previous','staging','on','other command','disabled','denied','write denied'){
    $env:LOCALAPPDATA=$canonical=Join-Path $root $case
    $env:APPDATA=$desktop=$canonical
    $hive=Join-Path $canonical 'hive'
    $destination=Join-Path $canonical 'Programs\pFlow'
    $cv="$hive\Software\Microsoft\Windows\CurrentVersion"
    $run="$cv\Run"
    $writes=[Collections.Generic.List[string]]::new()
    $old=$approved=$null
    $SharedModelDirectory='shared'
    New-Item -Type Directory -Path $cv -Force|Out-Null
    if($case -ne 'no run key'){New-Item -Type Directory -Path $run -Force|Out-Null}
    switch($case){
      'linked data' {
        New-Item -Type File "$canonical\other\login-on" -Force|Out-Null
        $linkType=if($env:OS -eq 'Windows_NT'){'Junction'}else{'SymbolicLink'}
        New-Item -Type $linkType -Path "$canonical\pFlow" -Target "$canonical\other"|Out-Null
      }
      'locked note' {New-Item -Type File "$canonical\pFlow\login-on" -Force|Out-Null}
      'update' {$SharedModelDirectory=$null}
      'redirected' {$canonical='other'}
      'installed' {New-Item -Type Directory $destination -Force|Out-Null}
      'old profile' {New-Item -Type File "$canonical\pFlow\settings.json" -Force|Out-Null}
      'kept on' {New-Item -Type File "$canonical\pFlow\login-on" -Force|Out-Null}
      {$_ -in 'kept approved','kept disabled'} {
        New-Item -Type File "$canonical\pFlow\login-on" -Force|Out-Null
        $approved=if($case -eq 'kept approved'){,([byte[]](2,0,0,0))}else{,([byte[]](7,0,0,0))}
        New-Item -Type Directory "$cv\Explorer\StartupApproved\Run32" -Force|Out-Null
      }
      'kept off' {New-Item -Type Directory "$canonical\pFlow" -Force|Out-Null}
      'installed with marker' {New-Item -Type File "$canonical\pFlow\login-on" -Force|Out-Null;New-Item -Type Directory $destination -Force|Out-Null}
      'registration' {New-Item -Type Directory "$cv\Uninstall\pFlow by Pesh" -Force|Out-Null}
      'shortcut' {New-Item -Type File "$canonical\Microsoft\Windows\Start Menu\Programs\pFlow by Pesh.lnk" -Force|Out-Null}
      'desktop' {New-Item -Type File "$desktop\pFlow by Pesh.lnk" -Force|Out-Null}
      'rollback' {New-Item -Type File "$destination.rollback" -Force|Out-Null}
      'previous' {New-Item -Type Directory "$destination.previous-$([guid]::NewGuid().ToString('N'))" -Force|Out-Null}
      'staging' {New-Item -Type Directory "$destination.new" -Force|Out-Null}
      'on' {$old='"pFlow.exe"'}
      'other command' {$old='other'}
      'disabled' {$approved=[byte[]](3,0,0,0);New-Item -Type Directory "$cv\Explorer\StartupApproved\Run" -Force|Out-Null}
    }
    $result=& $install
    if($case -eq 'linked data' -and !(Test-Path "$canonical\other\login-on")){throw 'Linked note deleted'}
    $expected=if($case -in 'fresh','no run key','kept on','kept approved'){"$run|pFlow by Pesh|`"$destination\pFlow.exe`"|String"}else{''}
    if(($writes -join ',').Replace('\','/') -cne $expected.Replace('\','/')){throw "FAIL: login $case"}
    if(($case -in 'denied','write denied','locked note') -ne ($result -contains "pFlow is installed. It could not set itself to open when you log in. You can turn that on in pFlow's Settings.")){throw "FAIL: login warning $case"}
    if($case -eq 'kept on'){
        # Switch Off, then install and uninstall a pre-marker copy with data kept.
        $writes.Clear()
        $null=& $install
        if($writes.Count){throw 'FAIL: old uninstall revived a consumed On choice'}
    }
    "PASS: login $case"
  }
} finally {
  $env:LOCALAPPDATA=$local;$env:APPDATA=$roaming
  if(Test-Path -LiteralPath $root){Remove-Item -LiteralPath $root -Recurse -Force}
}
