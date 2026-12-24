param(
    [ValidatePattern('^\d+\.\d+\.\d+(-[A-Za-z0-9.-]+)?$')]
    [string]$Version = '0.1.2'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$artifactRoot = Join-Path $projectRoot 'artifacts'
$stage = Join-Path $artifactRoot ('staging/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $stage | Out-Null
& dotnet publish (Join-Path $projectRoot 'WarpgateApprovalTray.csproj') -c Release -r win-x64 --self-contained true "-p:Version=$Version" -p:DebugType=None -p:DebugSymbols=false -o $stage
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
foreach ($name in @('README.md', 'LICENSE', 'NOTICE')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot $name) -Destination $stage
}
$archive = Join-Path $artifactRoot 'WarpgateApprovalTray-win-x64.zip'
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $archive -Force
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $artifactRoot 'SHA256SUMS.txt'), "$hash  WarpgateApprovalTray-win-x64.zip`n")
Write-Output "Release $Version prepared: $archive"
Write-Output "SHA256: $hash"
