param([switch]$SkipBuild, [string]$BuildDirectory = 'release\package-build')

$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
if (-not $SkipBuild) { & (Join-Path $projectDir 'build.ps1') -OutputDirectory $BuildDirectory }

$builtExe = Join-Path (Join-Path $projectDir $BuildDirectory) 'SpotifyHosts.exe'
if (-not (Test-Path -LiteralPath $builtExe)) { throw 'Не найден SpotifyHosts.exe. Запустите .\package.ps1 без параметра -SkipBuild.' }
$fileVersion = [version][System.Diagnostics.FileVersionInfo]::GetVersionInfo($builtExe).FileVersion
$packageVersion = '{0}.{1}.{2}' -f $fileVersion.Major, $fileVersion.Minor, $fileVersion.Build
$distDir = Join-Path $projectDir 'dist'
$stageDir = Join-Path $distDir ('package-' + [guid]::NewGuid().ToString('N'))
$archiveName = 'SpotifyHosts-' + $packageVersion
$packageDir = Join-Path $stageDir $archiveName
New-Item -ItemType Directory -Path $packageDir -Force | Out-Null
try {
    Copy-Item -LiteralPath $builtExe -Destination (Join-Path $packageDir 'SpotifyHosts.exe')
    Copy-Item -LiteralPath (Join-Path $projectDir 'SpotifyHosts.config') -Destination (Join-Path $packageDir 'SpotifyHosts.config')
    Copy-Item -LiteralPath (Join-Path $projectDir 'LICENSE') -Destination $packageDir
    $zipPath = Join-Path $distDir ($archiveName + '.zip')
    Compress-Archive -LiteralPath $packageDir -DestinationPath $zipPath -Force
    foreach ($assetName in @('SpotifyHosts.exe', 'SpotifyHosts.config')) {
        Copy-Item -LiteralPath (Join-Path $packageDir $assetName) -Destination $distDir -Force
    }
    if ($env:GITHUB_OUTPUT) {
        [System.IO.File]::AppendAllText($env:GITHUB_OUTPUT,
            'archive_path=' + $zipPath + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false)))
    }
    Write-Output ('Архив Spotify Hosts ' + $packageVersion + ' сохранён в ' + $zipPath)
} finally {
    $resolvedStage = [System.IO.Path]::GetFullPath($stageDir)
    $resolvedDist = [System.IO.Path]::GetFullPath($distDir).TrimEnd('\') + '\'
    if (-not $resolvedStage.StartsWith($resolvedDist, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Временная папка оказалась за пределами dist. Скрипт оставил её на месте.'
    }
    if (Test-Path -LiteralPath $resolvedStage) { Remove-Item -LiteralPath $resolvedStage -Recurse -Force }
}
