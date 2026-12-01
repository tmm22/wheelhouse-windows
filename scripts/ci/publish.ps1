# Publishes self-contained builds of Wheelhouse for x64 and Arm64 into publish/<arch>,
# with the background-removal model alongside (models/).
param([string]$Version = "1.0.0")
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot/../.."
foreach ($arch in 'x64', 'arm64') {
    $out = Join-Path $root "publish/$arch"
    dotnet publish (Join-Path $root 'src/Wheelhouse/Wheelhouse.csproj') -c Release -r "win-$arch" --self-contained `
        -p:Version=$Version -p:PublishReadyToRun=true -o $out
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $arch" }
    $models = Get-ChildItem (Join-Path $root 'models') -Filter *.onnx -ErrorAction SilentlyContinue
    if ($models) {
        New-Item -ItemType Directory -Force (Join-Path $out 'models') | Out-Null
        $models | Copy-Item -Destination (Join-Path $out 'models')
    } else {
        Write-Warning "No background-removal model in models/; the build will not remove backgrounds."
    }
    $size = (Get-ChildItem $out -Recurse | Measure-Object Length -Sum).Sum / 1MB
    Write-Host ("{0}: {1:N0} MB" -f $arch, $size)
}
