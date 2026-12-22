param(
    [Parameter(Mandatory=$true)][string]$Temoin,
    [string]$Candidat = (Join-Path (Split-Path $PSScriptRoot -Parent) 'LecteurSpectro-Identification-ILM-Materiaux.exe')
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$work = Join-Path $PSScriptRoot ('Resultats-cache-' + [Guid]::NewGuid().ToString('N').Substring(0,12))
New-Item -ItemType Directory -Path $work | Out-Null
$test = Join-Path $work 'VerifierCache184.exe'
& $compiler /nologo /target:exe /platform:x64 /r:System.Drawing.dll /r:System.Web.Extensions.dll "/out:$test" (Join-Path $PSScriptRoot 'VerifierCache184.cs')
if ($LASTEXITCODE -ne 0) { throw 'Compilation des contrôles impossible.' }
& $test ([IO.Path]::GetFullPath($Temoin)) ([IO.Path]::GetFullPath($Candidat)) (Join-Path $work 'Cas')
if ($LASTEXITCODE -ne 0) { throw 'Les contrôles de non-régression ont échoué.' }
Write-Host "Résultats : $work"
