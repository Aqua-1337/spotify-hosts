param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
if (-not $SkipBuild) { & (Join-Path $projectDir 'build.ps1') -OutputDirectory 'release\package-build' }

$builtExe = Join-Path $projectDir 'release\package-build\SpotifyHostsTray.exe'
if (-not (Test-Path -LiteralPath $builtExe)) { throw 'Run build.ps1 first.' }
$fileVersion = [version][System.Diagnostics.FileVersionInfo]::GetVersionInfo($builtExe).FileVersion
$packageVersion = '{0}.{1}.{2}' -f $fileVersion.Major, $fileVersion.Minor, $fileVersion.Build
$distDir = Join-Path $projectDir 'dist'
$stageDir = Join-Path $distDir ('package-' + [guid]::NewGuid().ToString('N'))
$archiveName = 'SpotifyHosts-' + $packageVersion
$packageDir = Join-Path $stageDir $archiveName
New-Item -ItemType Directory -Path $packageDir -Force | Out-Null
try {
    Copy-Item -LiteralPath $builtExe -Destination (Join-Path $packageDir 'SpotifyHosts.exe')
    Copy-Item -LiteralPath (Join-Path $projectDir 'SpotifyHostsTray.exe.config') -Destination (Join-Path $packageDir 'SpotifyHosts.exe.config')
    Copy-Item -LiteralPath (Join-Path $projectDir 'LICENSE') -Destination $packageDir
    $zipPath = Join-Path $distDir ($archiveName + '.zip')
    Compress-Archive -LiteralPath $packageDir -DestinationPath $zipPath -Force
    foreach ($assetName in @('SpotifyHosts.exe', 'SpotifyHosts.exe.config')) {
        Copy-Item -LiteralPath (Join-Path $packageDir $assetName) -Destination $distDir -Force
    }
    if ($env:GITHUB_OUTPUT) {
        [System.IO.File]::AppendAllText($env:GITHUB_OUTPUT,
            'archive_path=' + $zipPath + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false)))
    }
    Write-Output ('Packaged Spotify Hosts ' + $packageVersion + ': ' + $distDir)
} finally {
    $resolvedStage = [System.IO.Path]::GetFullPath($stageDir)
    $resolvedDist = [System.IO.Path]::GetFullPath($distDir).TrimEnd('\') + '\'
    if (-not $resolvedStage.StartsWith($resolvedDist, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to remove a staging directory outside dist.'
    }
    if (Test-Path -LiteralPath $resolvedStage) { Remove-Item -LiteralPath $resolvedStage -Recurse -Force }
}
