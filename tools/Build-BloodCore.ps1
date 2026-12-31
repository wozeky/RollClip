[CmdletBinding()]
param(
    [string]$BloodExe = "",
    [switch]$SkipTests,
    [string]$Target = "x86_64-pc-windows-msvc"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$PkgDir = Join-Path $RepoRoot "native/rollclip_blood"
$OutLibDir = Join-Path $PkgDir "bin/win-x64"
$OutHdrDir = Join-Path $PkgDir "include"

if ([string]::IsNullOrWhiteSpace($BloodExe)) {
    $candidates = @(
        (Get-Command blood -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
        (Join-Path $env:LOCALAPPDATA "Programs\Blood\bin\blood.exe"),
        (Join-Path $HOME ".blood\bin\blood.exe")
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }
    $BloodExe = $candidates | Select-Object -First 1
}

if ([string]::IsNullOrWhiteSpace($BloodExe) -or -not (Test-Path -LiteralPath $BloodExe)) {
    throw "Blood compiler (blood.exe) not found. Install Blood v0.0.28 first or pass -BloodExe."
}

# Ensure LLVM (clang.exe + lld-link.exe) is discoverable for Blood Windows linking
if (-not (Get-Command clang.exe -ErrorAction SilentlyContinue) -or -not (Get-Command lld-link.exe -ErrorAction SilentlyContinue)) {
    $llvmCandidates = @(
        "C:\Program Files\LLVM\bin",
        "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Tools\Llvm\x64\bin",
        "C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Tools\Llvm\x64\bin",
        "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Tools\Llvm\x64\bin",
        "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Tools\Llvm\x64\bin"
    )
    foreach ($dir in $llvmCandidates) {
        if ((Test-Path (Join-Path $dir "clang.exe")) -and (Test-Path (Join-Path $dir "lld-link.exe"))) {
            $env:PATH = "$dir;$env:PATH"
            $env:BLOOD_CC = Join-Path $dir "clang.exe"
            Write-Host "Added LLVM directory to PATH: $dir"
            break
        }
    }
}

New-Item -ItemType Directory -Force -Path $OutLibDir, $OutHdrDir | Out-Null
$dllPath = Join-Path $OutLibDir "rollclip_blood.dll"
$hdrPath = Join-Path $OutHdrDir "rollclip_blood.h"

Write-Host "==> Blood toolchain: $(& $BloodExe --version)"
Push-Location $PkgDir
try {
    Write-Host "==> Checking rollclip_blood..."
    & $BloodExe check
    if ($LASTEXITCODE -ne 0) { throw "blood check failed with exit code $LASTEXITCODE" }

    if (-not $SkipTests) {
        Write-Host "==> Testing rollclip_blood..."
        & $BloodExe test
        if ($LASTEXITCODE -ne 0) { throw "blood test failed with exit code $LASTEXITCODE" }
    }

    Write-Host "==> Building rollclip_blood.dll ($Target, release cdylib + C11 header)..."
    & $BloodExe build rollclip_blood --emit cdylib --emit-header $hdrPath --release --target $Target -o $dllPath
    if ($LASTEXITCODE -ne 0) { throw "blood build cdylib failed with exit code $LASTEXITCODE" }
} finally {
    Pop-Location
}

if (-not (Test-Path -LiteralPath $dllPath)) {
    throw "Expected output DLL was not produced: $dllPath"
}
Get-Item -LiteralPath $dllPath, $hdrPath | Format-Table Name, Length, FullName
