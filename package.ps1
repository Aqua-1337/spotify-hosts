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
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
try {
    Copy-Item -LiteralPath $builtExe -Destination (Join-Path $stageDir 'SpotifyHosts.exe')
    Copy-Item -LiteralPath (Join-Path $projectDir 'SpotifyHostsTray.exe.config') -Destination (Join-Path $stageDir 'SpotifyHosts.exe.config')
    foreach ($documentName in @('README.md', 'AUTHORS.md', 'CHANGELOG.md')) {
        Copy-Item -LiteralPath (Join-Path $projectDir $documentName) -Destination $stageDir
    }
    if (Test-Path -LiteralPath (Join-Path $projectDir 'LICENSE')) {
        Copy-Item -LiteralPath (Join-Path $projectDir 'LICENSE') -Destination $stageDir
    }
    Copy-Item -LiteralPath (Join-Path $projectDir 'docs') -Destination $stageDir -Recurse
    $zipPath = Join-Path $distDir ('SpotifyHosts-' + $packageVersion + '.zip')
    Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $zipPath -Force
    foreach ($assetName in @('SpotifyHosts.exe', 'SpotifyHosts.exe.config')) {
        Copy-Item -LiteralPath (Join-Path $stageDir $assetName) -Destination $distDir -Force
    }
    $sourceZipPath = Join-Path $distDir ('SpotifyHosts-Source-' + $packageVersion + '.zip')
    $sourceFiles = @('src', 'tests', 'docs', '.github', '.gitignore', '.gitattributes',
        'build.ps1', 'package.ps1', 'app.manifest', 'SpotifyHostsTray.exe.config',
        'README.md', 'AUTHORS.md', 'CHANGELOG.md', 'RELEASE_NOTES.md', 'LICENSE') |
        ForEach-Object { Join-Path $projectDir $_ }
    Compress-Archive -LiteralPath $sourceFiles -DestinationPath $sourceZipPath -Force
    $assetPaths = @((Join-Path $distDir 'SpotifyHosts.exe'),
        (Join-Path $distDir 'SpotifyHosts.exe.config'), $zipPath, $sourceZipPath)
    $hashLines = @($assetPaths | ForEach-Object {
        $assetHash = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()
        $assetHash + '  ' + [System.IO.Path]::GetFileName($_)
    })
    [System.IO.File]::WriteAllLines((Join-Path $distDir 'SHA256SUMS.txt'), $hashLines, [System.Text.Encoding]::ASCII)
    Write-Output ('Packaged Spotify Hosts ' + $packageVersion + ': ' + $distDir)
} finally {
    $resolvedStage = [System.IO.Path]::GetFullPath($stageDir)
    $resolvedDist = [System.IO.Path]::GetFullPath($distDir).TrimEnd('\') + '\'
    if (-not $resolvedStage.StartsWith($resolvedDist, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to remove a staging directory outside dist.'
    }
    if (Test-Path -LiteralPath $resolvedStage) { Remove-Item -LiteralPath $resolvedStage -Recurse -Force }
}
