<#
.SYNOPSIS
Downloads the subject-detection model that background removal uses (ISNet general-use, ONNX,
Apache-2.0 - see models/README.md) and verifies its SHA-256.

.EXAMPLE
scripts/fetch-model.ps1                      # into .\models (git-ignored)

.EXAMPLE
scripts/fetch-model.ps1 -Destination out\models   # somewhere else, e.g. an app's output folder
#>
param(
    [string]$Destination = (Join-Path (Join-Path $PSScriptRoot '..') 'models')
)

$ErrorActionPreference = 'Stop'
$name = 'isnet-general-use.onnx'
$url = "https://github.com/danielgatis/rembg/releases/download/v0.0.0/$name"
$sha256 = '60920e99c45464f2ba57bee2ad08c919a52bbf852739e96947fbb4358c0d964a'

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$dest = Join-Path (Resolve-Path $Destination) $name

if ((Test-Path $dest) -and ((Get-FileHash $dest -Algorithm SHA256).Hash -eq $sha256)) {
    Write-Host "$dest is already up to date."
    return
}

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) "$name.$([System.Guid]::NewGuid().ToString('N'))"
try {
    Write-Host "Downloading $name (179 MB)..."
    # The progress bar slows Invoke-WebRequest down a lot on Windows PowerShell 5.1.
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -Uri $url -OutFile $tmp -UseBasicParsing -MaximumRedirection 5
    $actual = (Get-FileHash $tmp -Algorithm SHA256).Hash
    if ($actual -ne $sha256) {
        throw "Checksum mismatch for ${name}: expected $sha256, got $($actual.ToLowerInvariant())."
    }
    Move-Item -Force -Path $tmp -Destination $dest
    Write-Host "Saved $dest"
}
finally {
    if (Test-Path $tmp) { Remove-Item -Force $tmp }
}
