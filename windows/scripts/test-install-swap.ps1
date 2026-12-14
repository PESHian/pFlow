# Exercise the shipped functions on synthetic directories, without running an installer.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\WindowsArchitecture.ps1"
$tree=[Management.Automation.Language.Parser]::ParseFile("$PSScriptRoot\update-install.ps1",[ref]$null,[ref]$null)
$definition=$tree.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-PFlowDownload'},$true)
. ([scriptblock]::Create($definition.Extent.Text))
$page='https://github.com/PESHian/pFlow/releases/tag/fictional-fixture'
$start=Get-PFlowDownload $page
if (!$start.UseShellExecute -or $start.FileName -cne $page -or $start.Arguments) { throw 'release page' }
foreach ($bad in $page.Replace('github.com','example.com'), $page.Replace('PESHian','other'), "$page/other", "$page quote", ($page+'"'), "$page`n", $page.Replace('fictional-fixture','..')) {
    if (Get-PFlowDownload $bad) { throw 'unsafe release page' }
}
'PASS: release page and seven invalid addresses'
Add-Type @'
using System.IO;
using System.Threading;
public static class HeldFile {
    public static void Hold(string path) {
        var file = File.OpenRead(path);
        new Thread(() => { Thread.Sleep(1500); file.Dispose(); }).Start();
    }
}
'@
$root=Join-Path $env:TEMP ('pflow-swap-'+[Guid]::NewGuid().ToString('N'))
try {
    $from=New-Item -ItemType Directory "$root\old" -Force
    [IO.File]::WriteAllText("$from\test","fixture")
    [HeldFile]::Hold("$from\test")
    $clock=[Diagnostics.Stopwatch]::StartNew()
    Move-PFlowDirectory $from.FullName "$root\new"
    if($clock.ElapsedMilliseconds -lt 1400 -or !(Test-Path "$root\new\test")){throw 'transient hold'}
    "PASS: transient hold $($clock.ElapsedMilliseconds) ms"
    $reader=[IO.File]::OpenRead("$root\new\test")
    try {
        $failed=$false
        $clock.Restart()
        try {Move-PFlowDirectory "$root\new" $from.FullName} catch [IO.IOException],[UnauthorizedAccessException] {$failed=$true}
        if(!$failed -or $clock.ElapsedMilliseconds -lt 3950 -or !(Test-Path "$root\new\test")){throw 'permanent hold'}
        "PASS: permanent hold $($clock.ElapsedMilliseconds) ms"
    } finally { $reader.Dispose() }
    Move-PFlowDirectory "$root\new" $from.FullName
    'PASS: next attempt'
} finally { if(Test-Path $root){Remove-Item -LiteralPath $root -Recurse -Force} }
