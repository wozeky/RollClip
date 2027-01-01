$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot
$fxc = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\fxc.exe" |
  Sort-Object FullName -Descending | Select-Object -First 1
foreach ($entry in 'Backdrop','Reduce','Adapt','Composite') {
    & $fxc.FullName /nologo /T cs_5_0 /E $entry /O3 /Fo "$entry.cso" Glass.hlsl
}
dotnet run -c Release
foreach ($scene in 'grid','wave') {
    ffmpeg -loglevel error -y -f rawvideo -pixel_format bgra -video_size 960x540 -framerate 60 -i "$scene.bgra" -c:v h264_mf -b:v 16M -pix_fmt yuv420p -movflags +faststart "out/$scene.mp4"
    $progress = ffmpeg -v error -xerror -progress pipe:1 -i "out/$scene.mp4" -f null -
    $count = ($progress | Where-Object { $_ -match '^frame=' } | Select-Object -Last 1) -replace '^frame=', ''
    if ($count -ne '240') { throw "Unexpected frame count: $count" }
    Remove-Item "$scene.bgra"
}
