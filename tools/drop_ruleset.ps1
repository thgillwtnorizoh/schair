# Builds schair and delivers the DLL: lazer closed -> straight into its rulesets folder; lazer open -> into drop/, to be copied by hand.
param([string]$rulesets = 'E:\osu-lazer\rulesets')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$name = 'osu.Game.Rulesets.Schair.dll'
dotnet build "$root\src\Schair\Schair.csproj" -c Release --no-incremental -nologo -v q | Select-String 'error' | Select-Object -First 5
if ($LASTEXITCODE -ne 0) { Write-Output 'build failed, nothing delivered'; exit 1 }
$dll = "$root\src\Schair\bin\Release\net10.0\$name"
# osu! stable has the same program name; only a path known to be elsewhere counts as "not lazer".
$open = @(Get-Process 'osu!' -ErrorAction SilentlyContinue | Where-Object { -not $_.Path -or $_.Path -like '*osulazer*' }).Count -gt 0
$to = "$root\drop"
if (-not $open -and (Test-Path $rulesets)) { $to = $rulesets }
New-Item -ItemType Directory -Force $to | Out-Null
Copy-Item $dll "$to\$name" -Force
if ((Get-FileHash $dll).Hash -ne (Get-FileHash "$to\$name").Hash) { Write-Output 'copy differs'; exit 1 }
Write-Output "lazer open: $open; delivered to $to\$name"
