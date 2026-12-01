# Publishes self-contained builds of Wheelhouse for x64 and Arm64 into publish/<arch>,
# with the background-removal model alongside (models/, copied by the app project).
param([string]$Version = "1.0.0")
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot/../.."
foreach ($arch in 'x64', 'arm64') {
    $out = Join-Path $root "publish/$arch"
    dotnet publish (Join-Path $root 'src/Wheelhouse/Wheelhouse.csproj') -c Release -r "win-$arch" --self-contained `
        -p:Version=$Version -p:PublishReadyToRun=true -o $out
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $arch" }
    # The app project copies models/*.onnx into the output (see src/Wheelhouse/Wheelhouse.csproj).
    if (-not (Get-ChildItem (Join-Path $out 'models') -Filter *.onnx -ErrorAction SilentlyContinue)) {
        Write-Warning "No background-removal model in models/; this build can only colour-key backgrounds."
    }
    $size = (Get-ChildItem $out -Recurse | Measure-Object Length -Sum).Sum / 1MB
    Write-Host ("{0}: {1:N0} MB" -f $arch, $size)
}
