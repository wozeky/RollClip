param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Pin the exact engine and accompanying notices independently of ZIP metadata.
$url = "https://github.com/wozeky/RollClip/releases/download/v2.0.0/RollClip-win-x64.zip"
$expected = @{
  "LICENSE.txt" = "da7eabb7bafdf7d3ae5e9f223aa5bdc1eece45ac569dc21b3b037520b4464768"
  "SOURCE.txt" = "00a7788b9cc171398987ebcba3a68856db93bfaec1fd52670e0e5e6647893d9f"
  "bin/ffmpeg.exe" = "f1fd3fac2c232beefac9b2fed33affcaf92d0495ca06bfe984f99b2217631cec"
}
$zip = Join-Path ([IO.Path]::GetTempPath()) ("rollclip-engine-" + [Guid]::NewGuid().ToString("N") + ".zip")
try {
  curl.exe --fail --location --retry 2 --max-time 180 --output $zip $url
  if ($LASTEXITCODE -ne 0) {
    # Bootstrap the first 2.0 build before its release assets exist.
    curl.exe --fail --location --retry 2 --max-time 180 --output $zip "https://github.com/wozeky/RollClip/releases/download/v1.0.0-final/RollClip-win-x64.zip"
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne "93e5b1188aed096521dc795cfa5e946a42623e338591b2404d314c994ec35a08") {
      throw "Capture engine bootstrap failed."
    }
  }
  $archive = [IO.Compression.ZipFile]::OpenRead($zip)
  try {
    foreach ($name in $expected.Keys) {
      $entry = $archive.GetEntry("ffmpeg/$name")
      if (-not $entry) { throw "Missing capture engine file: $name" }
      $stream = $entry.Open()
      try { $actual = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
      finally { $stream.Dispose() }
      if ($actual -ne $expected[$name]) { throw "Capture engine checksum mismatch: $name" }
    }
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
