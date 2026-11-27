#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $Iscc,
    [switch] $PortableOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/PCClear.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$output = Join-Path $root "release/$version"
$portable = Join-Path $output 'portable'

if (!$PortableOnly -and !$Iscc) {
    $Iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    if (!$Iscc) {
        $Iscc = foreach ($base in ($env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA 'Programs'))) {
            if (!$base) { continue }
            foreach ($edition in 'Inno Setup 7', 'Inno Setup 6') {
                $candidate = Join-Path $base "$edition/ISCC.exe"
                if (Test-Path -LiteralPath $candidate -PathType Leaf) { $candidate }
            }
        }
        $Iscc = $Iscc | Select-Object -First 1
    }
}
if (!$PortableOnly -and (!$Iscc -or !(Test-Path -LiteralPath $Iscc -PathType Leaf))) {
    throw 'Установите Inno Setup 6.6+ или 7, либо передайте путь к ISCC.exe через -Iscc.'
}

dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $portable
if ($LASTEXITCODE -ne 0) { throw "Сборка завершилась с кодом $LASTEXITCODE." }

$app = Join-Path $portable 'PC Clear.exe'
$test = Start-Process -FilePath $app -ArgumentList '--self-test' -WorkingDirectory $output -WindowStyle Hidden -Wait -PassThru
if ($test.ExitCode -ne 0) {
    $errorLog = Join-Path $output 'pc-clear-test-error.txt'
    if (Test-Path -LiteralPath $errorLog) { Get-Content -LiteralPath $errorLog }
    throw "Встроенная проверка завершилась с кодом $($test.ExitCode)."
}

$files = 'PC Clear.exe', 'ThirdPartyNotices.txt', 'DotNet-LICENSE.txt', 'DotNet-ThirdPartyNotices.txt', 'WindowsDesktop-LICENSE.txt'
$payload = foreach ($name in $files) {
    (Get-Item -LiteralPath (Join-Path $portable $name)).FullName
}
$zip = Join-Path $output "PC-Clear-Portable-$version-win-x64.zip"
Compress-Archive -LiteralPath $payload -DestinationPath $zip -CompressionLevel Fastest -Force
$assets = @($zip)

if (!$PortableOnly) {
    $installerScript = Join-Path $PSScriptRoot 'PC-Clear.iss'
    & $Iscc "/DVersion=$version" "/DAppFiles=$portable" "/O$output" $installerScript
    if ($LASTEXITCODE -ne 0) { throw "Сборка установщика завершилась с кодом $LASTEXITCODE." }
    $assets += (Get-Item -LiteralPath (Join-Path $output "PC-Clear-Setup-$version-win-x64.exe")).FullName
}

$checksums = foreach ($asset in $assets) {
    $hash = (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $asset)"
}
$checksums | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding Ascii
Write-Output "Артефакты сборки сохранены в $output"
