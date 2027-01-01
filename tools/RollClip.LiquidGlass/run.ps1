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
    ffmpeg -loglevel error -y -f rawvideo -pixel_format bgra -video_size 960x540 -framerate 60 -i "$scene.bgra" -c:v libx264 -crf 15 -pix_fmt yuv420p -movflags +faststart "out/$scene.mp4"
    Remove-Item "$scene.bgra"
}
