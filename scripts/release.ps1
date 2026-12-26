param(
    [switch]$SkipSign
)

$ErrorActionPreference = "Stop"

$repo = Split-Path -Parent $PSScriptRoot
$props = [xml](Get-Content -Raw -LiteralPath (Join-Path $repo "Directory.Build.props"))
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "Version not found in Directory.Build.props" }

$appProj = Join-Path $repo "src\HidShaper.App\HidShaper.App.csproj"
$mappings = Join-Path $repo "mappings"
$iss = Join-Path $repo "installer\HidShaper.iss"
$artifactsRoot = Join-Path $repo "artifacts"
$artifacts = Join-Path $artifactsRoot "release"
$publishDir = Join-Path $artifacts "publish"
$portableDir = Join-Path $artifacts "portable"
$releaseDir = Join-Path $repo "release"
$portableZip = Join-Path $releaseDir "hidshaper-$version-portable.zip"
$setupOut = Join-Path $releaseDir "hidshaper-$version-setup.exe"
$checksums = Join-Path $releaseDir "SHA256SUMS.txt"

if (Test-Path -LiteralPath $artifacts) { Remove-Item -LiteralPath $artifacts -Recurse -Force }
New-Item -ItemType Directory -Force -Path $artifacts, $releaseDir, $portableDir | Out-Null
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

function Find-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $kits = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path -LiteralPath $kits) {
        $candidate = Get-ChildItem -LiteralPath $kits -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
            Sort-Object FullName -Descending | Select-Object -First 1
        if ($candidate) { return $candidate.FullName }
    }
    return $null
}

function Invoke-Sign([string]$Path) {
    if ($SkipSign) {
        Write-Host ("Signing skipped: " + (Split-Path -Leaf $Path))
        return
    }
    $signtool = Find-SignTool
    if (-not $signtool) {
        throw "signtool.exe not found (Windows SDK). Install it or pass -SkipSign for a local unsigned build."
    }
    $signArgs = @("sign", "/fd", "SHA256", "/tr", "http://timestamp.digicert.com", "/td", "SHA256")
    if ($env:HIDSHAPER_SIGN_PFX) {
        if (-not $env:HIDSHAPER_SIGN_PFX_PASSWORD) {
            throw "HIDSHAPER_SIGN_PFX_PASSWORD is required when HIDSHAPER_SIGN_PFX is set."
        }
        $signArgs += @("/f", $env:HIDSHAPER_SIGN_PFX, "/p", $env:HIDSHAPER_SIGN_PFX_PASSWORD)
    }
    elseif ($env:HIDSHAPER_SIGN_THUMBPRINT) {
        $signArgs += @("/sha1", $env:HIDSHAPER_SIGN_THUMBPRINT)
    }
    else {
        throw "Set HIDSHAPER_SIGN_THUMBPRINT or HIDSHAPER_SIGN_PFX (+ HIDSHAPER_SIGN_PFX_PASSWORD), or pass -SkipSign."
    }
    $signArgs += $Path
    & $signtool @signArgs
    if ($LASTEXITCODE -ne 0) { throw "signtool sign failed: $Path" }
    & $signtool verify /pa /v $Path
    if ($LASTEXITCODE -ne 0) { throw "signtool verify failed: $Path" }
}

$iscc = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
if (-not $iscc) {
    $isccCmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($isccCmd) { $iscc = $isccCmd.Source }
}
if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found. Install it with: winget install JRSoftware.InnoSetup" }

Write-Host "=== 1/4 Publish framework-dependent single-file ==="
dotnet publish $appProj -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:Version=$version -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
$exe = Join-Path $publishDir "hidshaper.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "published exe not found: $exe" }
Invoke-Sign $exe

Write-Host "=== 2/4 Portable archive ==="
Copy-Item -LiteralPath $exe -Destination (Join-Path $portableDir "hidshaper.exe") -Force
Copy-Item -LiteralPath $mappings -Destination (Join-Path $portableDir "mappings") -Recurse -Force
New-ZipFromDirectory $portableDir $portableZip

Write-Host "=== 3/4 Setup executable (Inno Setup 6) ==="
if (Test-Path -LiteralPath $setupOut) { Remove-Item -LiteralPath $setupOut -Force }
& $iscc "/DMyAppVersion=$version" $iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compile failed" }
if (-not (Test-Path -LiteralPath $setupOut)) { throw "setup executable not found: $setupOut" }
Invoke-Sign $setupOut

Write-Host "=== 4/4 Checksums ==="
$checksumLines = @($portableZip, $setupOut) | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash -Algorithm SHA256 -LiteralPath $_).Hash.ToLowerInvariant(), (Split-Path -Leaf $_)
}
Set-Content -LiteralPath $checksums -Value $checksumLines -Encoding ascii

Write-Host ""
Write-Host "Release files:"
Get-ChildItem -LiteralPath $releaseDir | Select-Object Name, Length | Format-Table -AutoSize
Write-Host ("Portable:  " + $portableZip)
Write-Host ("Installer: " + $setupOut)
Write-Host ("Checksums: " + $checksums)

# Intermediate publish/staging folders are not needed after the release artifacts exist.
if (Test-Path -LiteralPath $artifactsRoot) { Remove-Item -LiteralPath $artifactsRoot -Recurse -Force }
