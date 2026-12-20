$ErrorActionPreference = 'Stop'

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'Compilateur C# .NET Framework introuvable.'
}

$output = Join-Path $PSScriptRoot 'LecteurSpectro-Identification-ILM-Materiaux.exe'
$source = Join-Path $PSScriptRoot 'LecteurSpectro.cs'
$identification = Join-Path $PSScriptRoot 'Identification.cs'
$logo = Join-Path $PSScriptRoot 'Assets\logo-ilm.png'

& $compiler /nologo /utf8output /target:winexe /platform:x64 /optimize+ `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
    "/resource:$logo,LecteurSpectro.LogoILM.png" "/out:$output" $source $identification (Join-Path $PSScriptRoot 'Detection.cs') (Join-Path $PSScriptRoot 'Ajustement.cs') (Join-Path $PSScriptRoot 'AssistantLocal.cs') (Join-Path $PSScriptRoot 'Alias.cs') (Join-Path $PSScriptRoot 'AliasInspector.cs') (Join-Path $PSScriptRoot 'Parcours.cs') (Join-Path $PSScriptRoot 'Rapide.cs') (Join-Path $PSScriptRoot 'Rapport.cs') (Join-Path $PSScriptRoot 'CacheCartographies.cs')
if ($LASTEXITCODE -ne 0) {
    throw "La compilation a échoué (code $LASTEXITCODE)."
}
Get-Item -LiteralPath $output | Select-Object FullName, Length, LastWriteTime
