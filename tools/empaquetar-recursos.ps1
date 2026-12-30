# Empaqueta los recursos que el proyecto incrusta desde ..\Azura (fondos, videos, cursores, sonidos) para que
# GitHub Actions pueda compilar sin guardarlos en el repositorio. Se sube una sola vez (y cada vez que cambien) a la
# Release «recursos» del repositorio; su SHA-256 queda fijado en installer\recursos.sha256. Ver docs/PUBLICAR.md.
#   powershell -ExecutionPolicy Bypass -File tools\empaquetar-recursos.ps1
param([string]$Salida = (Join-Path $PSScriptRoot "..\..\azura-recursos.zip"))
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$origen = (Resolve-Path (Join-Path $PSScriptRoot "..\..\Azura")).Path
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("azura-recursos-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
$base = Join-Path $tmp "Azura"
New-Item -ItemType Directory -Force $base | Out-Null
foreach ($d in "Wallpapers", "Videos", "Cursores", "Sonidos") {
    Copy-Item -Recurse (Join-Path $origen $d) (Join-Path $base $d)
}
if (Test-Path $Salida) { Remove-Item $Salida -Confirm:$false }
[IO.Compression.ZipFile]::CreateFromDirectory($tmp, $Salida, [IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item -Recurse -Force $tmp -Confirm:$false
$hash = (Get-FileHash $Salida -Algorithm SHA256).Hash.ToLowerInvariant()
$fijo = Join-Path $PSScriptRoot "..\installer\recursos.sha256"
[IO.File]::WriteAllText($fijo, "$hash  azura-recursos.zip`n", (New-Object Text.UTF8Encoding($false)))
"Recursos: $Salida ($([math]::Round((Get-Item $Salida).Length / 1MB)) MB)"
"SHA-256:  $hash (guardado en installer\recursos.sha256: haz commit de ese archivo)"
