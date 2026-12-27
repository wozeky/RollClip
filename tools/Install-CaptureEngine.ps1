param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Upstream rotates autobuilds. This release contains the previously verified LGPL engine,
# its license and corresponding-source pointers. Never execute an unverified download.
$url = "https://github.com/wozeky/RollClip/releases/download/v1.0.0-final/RollClip-win-x64.zip"
$hash = "93e5b1188aed096521dc795cfa5e946a42623e338591b2404d314c994ec35a08"
$zip = Join-Path ([IO.Path]::GetTempPath()) ("rollclip-engine-" + [Guid]::NewGuid().ToString("N") + ".zip")
try {
  curl.exe --fail --location --retry 2 --max-time 180 --output $zip $url
  if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $hash) {
    throw "Capture engine archive download or SHA-256 verification failed."
  }
  $archive = [IO.Compression.ZipFile]::OpenRead($zip)
  try {
    New-Item -ItemType Directory -Force -Path (Join-Path $Destination "bin") | Out-Null
    foreach ($name in "LICENSE.txt", "SOURCE.txt", "bin/ffmpeg.exe") {
      $entry = $archive.GetEntry("ffmpeg/$name")
      if (-not $entry) { throw "Missing capture engine file: $name" }
      [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $Destination $name), $true)
    }
  } finally { $archive.Dispose() }
  $filters = & (Join-Path $Destination "bin/ffmpeg.exe") -hide_banner -filters
  if ($LASTEXITCODE -ne 0 -or -not ($filters -match "\bgfxcapture\b") -or -not ($filters -match "\bddagrab\b")) {
    throw "The pinned FFmpeg build is missing required Windows capture filters (gfxcapture/ddagrab)."
  }
} finally {
  Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue
}
