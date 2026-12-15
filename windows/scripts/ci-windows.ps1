param([Parameter(Mandatory=$true)][ValidateSet('arm64','x64','x86')][string]$Architecture)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
& "$PSScriptRoot\test-login.ps1"
& "$PSScriptRoot\test-listener-install.ps1"
$root = Split-Path $PSScriptRoot -Parent
$rid = "win-$Architecture"
# These payloads are what the package is made from, so this is the release build (W6).
& "$PSScriptRoot\build-windows.ps1" -Architecture $Architecture -Release
$dist = "$root\dist\$rid"
$checks = "$root\dist\checks-$Architecture"
dotnet publish "$root\PFlow.WindowsTests" -c Release -r $rid --self-contained true -p:RuntimeFrameworkVersion=10.0.13 -o $checks
if ($LASTEXITCODE) { throw 'Native check build failed.' }
& "$checks\PFlow.WindowsTests.exe"
if ($LASTEXITCODE) { throw 'Architecture ABI/private clipboard checks failed.' }
# Keep model weights outside the payload; the universal ZIP stores one shared copy.
$shared = "$root\dist\shared\models"
New-Item -ItemType Directory -Force $shared | Out-Null
$model = "$shared\ggml-base-q5_1.bin"
Invoke-WebRequest -UseBasicParsing 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin' -OutFile $model
if ((Get-Item $model).Length -ne 59707625 -or (Get-FileHash $model -Algorithm SHA256).Hash -ne '422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898') { throw 'Pinned speech model verification failed.' }
New-Item -ItemType Directory -Force "$dist\models" | Out-Null
Copy-Item $model "$dist\models\ggml-base-q5_1.bin"
$audio = "$env:LOCALAPPDATA\pFlowBuild\whisper\whisper.cpp-1.9.5\samples\jfk.wav"
& "$checks\PFlow.WindowsTests.exe" --architecture-speech $dist $audio
if ($LASTEXITCODE) { throw 'Native offline transcription/reuse checks failed.' }
Remove-Item "$dist\models\ggml-base-q5_1.bin"
if ($Architecture -ne 'x86') {
    python "$PSScriptRoot\prepare-parakeet.py" --architecture $Architecture --payload $dist
    if ($LASTEXITCODE) { throw 'Parakeet runtime preparation failed.' }
    & "$dist\text-engine\llama-completion.exe" --version
    if ($LASTEXITCODE) { throw 'Bundled optional text engine could not load.' }
}
$packages = (dotnet nuget locals global-packages --list).Split(' ',2)[1].Trim()
foreach ($name in @('microsoft.netcore.app.runtime','microsoft.windowsdesktop.app.runtime')) {
    $package = Join-Path $packages "$name.$rid\10.0.13"
    Get-ChildItem $package -File | Where-Object { $_.Name -match 'LICENSE|NOTICE' } | ForEach-Object {
        Copy-Item $_.FullName "$dist\Licenses\$name-$($_.Name)"
    }
}
$version = ([xml](Get-Content "$root\PFlow.App\PFlow.App.csproj")).Project.PropertyGroup.Version
"pFlow $version; $rid; source $env:GITHUB_SHA; .NET 10.0.13; native CPU baseline" | Set-Content "$dist\BUILD.txt" -Encoding ASCII
if (Get-ChildItem $dist -Filter '*.pdb' -Recurse) { throw 'Debug symbols must not be distributed.' }
Write-Output "PASS: $rid native ABI, private clipboard, saved-audio CPU transcription and resident reuse."
