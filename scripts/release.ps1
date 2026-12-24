$ErrorActionPreference = "Stop"

$repo = Split-Path -Parent $PSScriptRoot
$props = [xml](Get-Content -Raw -LiteralPath (Join-Path $repo "Directory.Build.props"))
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "Version not found in Directory.Build.props" }

$appProj = Join-Path $repo "src\HidShaper.App\HidShaper.App.csproj"
$mappings = Join-Path $repo "mappings"
$setupSrc = Join-Path $repo "installer\Setup.cs"
$setupManifest = Join-Path $repo "installer\setup.manifest"
$artifactsRoot = Join-Path $repo "artifacts"
$artifacts = Join-Path $artifactsRoot "release"
$publishDir = Join-Path $artifacts "publish"
$portableDir = Join-Path $artifacts "portable"
$payloadDir = Join-Path $artifacts "payload"
$payloadZip = Join-Path $artifacts "payload.zip"
$releaseDir = Join-Path $repo "release"
$portableZip = Join-Path $releaseDir "hidshaper-$version-portable.zip"
$setupOut = Join-Path $releaseDir "hidshaper-$version-setup.exe"

if (Test-Path -LiteralPath $artifacts) { Remove-Item -LiteralPath $artifacts -Recurse -Force }
New-Item -ItemType Directory -Force -Path $artifacts, $releaseDir, $portableDir, $payloadDir | Out-Null
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-ZipFromDirectory([string]$SourceDir, [string]$ZipPath) {
    if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
    $root = (Resolve-Path -LiteralPath $SourceDir).Path
    $zip = [System.IO.Compression.ZipFile]::Open($ZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        Get-ChildItem -LiteralPath $root -Recurse -File | ForEach-Object {
            $rel = $_.FullName.Substring($root.Length + 1).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $_.FullName, $rel, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }
}

Write-Host "=== 1/3 Publish framework-dependent single-file ==="
dotnet publish $appProj -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:Version=$version -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
$exe = Join-Path $publishDir "hidshaper.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "published exe not found: $exe" }

Write-Host "=== 2/3 Portable archive ==="
Copy-Item -LiteralPath $exe -Destination (Join-Path $portableDir "hidshaper.exe") -Force
Copy-Item -LiteralPath $mappings -Destination (Join-Path $portableDir "mappings") -Recurse -Force
New-ZipFromDirectory $portableDir $portableZip

Write-Host "=== 3/3 Setup executable (embedded payload) ==="
Copy-Item -LiteralPath $exe -Destination (Join-Path $payloadDir "hidshaper.exe") -Force
New-ZipFromDirectory $payloadDir $payloadZip

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "csc.exe (.NET Framework 4.8) not found: $csc" }
$fw = Split-Path -Parent $csc
$refNames = @(
    "System.Windows.Forms.dll",
    "System.Drawing.dll",
    "System.IO.Compression.dll",
    "System.IO.Compression.FileSystem.dll",
    "Microsoft.CSharp.dll"
)
if (Test-Path -LiteralPath $setupOut) { Remove-Item -LiteralPath $setupOut -Force }
$cscArgs = @("/nologo", "/target:winexe", "/optimize+")
$cscArgs += "/out:$setupOut"
$cscArgs += "/win32manifest:$setupManifest"
$cscArgs += "/resource:$payloadZip,payload.zip"
foreach ($refName in $refNames) { $cscArgs += "/r:" + (Join-Path $fw $refName) }
$cscArgs += $setupSrc
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "installer compile failed" }

Write-Host ""
Write-Host "Release files:"
Get-ChildItem -LiteralPath $releaseDir | Select-Object Name, Length | Format-Table -AutoSize
Write-Host ("Portable:  " + $portableZip)
Write-Host ("Installer: " + $setupOut)

# Intermediate publish/staging folders are not needed after the release artifacts exist.
if (Test-Path -LiteralPath $artifactsRoot) { Remove-Item -LiteralPath $artifactsRoot -Recurse -Force }
