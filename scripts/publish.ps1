<#
.SYNOPSIS
  Compila, testa e publica o PX Optimize (win-x64 ou win-arm64), gera hashes SHA-256 e, se o Inno Setup estiver instalado, o instalador.
.EXAMPLE
  .\scripts\publish.ps1
  .\scripts\publish.ps1 -Runtime win-arm64 -SkipTests
#>
param(
    [ValidateSet("win-x64", "win-arm64")] [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [switch]$SkipTests,
    [switch]$FrameworkDependent
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root "artifacts\$Runtime"

if (-not $SkipTests) {
    dotnet test (Join-Path $root "PXOptimize.sln") -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "Testes falharam. Publicação interrompida." }
}

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$sc = if ($FrameworkDependent) { "false" } else { "true" }
dotnet publish (Join-Path $root "src\PXOptimize.App\PXOptimize.App.csproj") -c $Configuration -r $Runtime --self-contained $sc -o $out -p:DebugType=None --nologo
if ($LASTEXITCODE -ne 0) { throw "Falha no dotnet publish." }
# O worker privilegiado é publicado junto (referência de projeto); garante que está presente.
if (-not (Test-Path (Join-Path $out "PXOptimize.PrivilegedWorker.exe"))) { throw "PXOptimize.PrivilegedWorker.exe ausente na publicação." }

# Verificação de integridade: manifesto de hashes de todos os arquivos publicados.
$manifest = Join-Path $out "SHA256SUMS.txt"
Get-ChildItem $out -Recurse -File | Where-Object Name -ne "SHA256SUMS.txt" | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.FullName.Substring($out.Length + 1)
} | Set-Content -Encoding utf8 $manifest
Write-Host "Publicado em $out"

# Assinatura digital (opcional): defina PX_SIGN_CERT_THUMBPRINT com a impressão digital do certificado de assinatura de código.
if ($env:PX_SIGN_CERT_THUMBPRINT) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
    if ($signtool) {
        foreach ($exe in Get-ChildItem $out -Filter "PXOptimize*.exe") {
            & $signtool.FullName sign /sha1 $env:PX_SIGN_CERT_THUMBPRINT /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $exe.FullName
        }
    } else { Write-Warning "signtool.exe não encontrado (Windows SDK). Executáveis não assinados." }
}

$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc "/DSourceDir=$out" "/DArch=$Runtime" (Join-Path $root "installer\PXOptimize.iss")
    Write-Host "Instalador gerado em $(Join-Path $root 'artifacts\installer')"
} else {
    Write-Warning "Inno Setup 6 não encontrado: instalador não gerado. A pasta publicada funciona como versão portátil."
}
