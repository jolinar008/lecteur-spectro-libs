$ErrorActionPreference = 'Stop'

$checksums = @{}
foreach ($line in Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SHA256SUMS.txt')) {
    if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') {
        $checksums[$matches[2]] = $matches[1]
    }
}

foreach ($name in @('Aalto-LASOLIBS.zip', 'NIST-ASD-5.12.zip')) {
    $relative = 'Bases/' + $name
    $archive = Join-Path $PSScriptRoot $relative
    if (-not (Test-Path -LiteralPath $archive)) { throw "Archive absente : $archive" }
    if (-not $checksums.ContainsKey($relative)) { throw "Empreinte absente : $relative" }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $checksums[$relative]) {
        throw "Archive endommagée ou modifiée : $relative"
    }
    Write-Host "Extraction de $name..."
    Expand-Archive -LiteralPath $archive -DestinationPath $PSScriptRoot -Force
}

Write-Host 'Bases Aalto et NIST installées à côté du lecteur.'
Write-Host 'ChemiCam est facultative : son lien et ses instructions figurent dans README.md.'
