param([string]$OutputDirectory = 'release')

$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
$compilerPath = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compilerPath)) { throw 'Не найден компилятор C#. Установите .NET Framework 4.8 или новее.' }
$releaseDir = Join-Path $projectDir $OutputDirectory
New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
if (-not ('SpotifyHostsTray.AppIcon' -as [type])) {
    $drawing = @('System.Drawing')
    if ($PSVersionTable.PSEdition -eq 'Core') {
        $drawing = @('System.Drawing.Common','System.Drawing.Primitives','System.ComponentModel.Primitives')
        $drawing += @(Get-ChildItem -LiteralPath $PSHOME -Filter 'System.Private.Windows.*.dll' | ForEach-Object FullName)
    }
    Add-Type -Path (Join-Path $projectDir 'src\AppIcon.cs') -ReferencedAssemblies $drawing
}
[SpotifyHostsTray.AppIcon]::Save((Join-Path $releaseDir 'app.ico'))
$references = @('/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Runtime.Serialization.dll','/r:System.Configuration.dll','/r:Microsoft.CSharp.dll')
$sourceFiles = @(Get-ChildItem -LiteralPath (Join-Path $projectDir 'src') -File -Filter '*.cs' |
    Where-Object { $_.Name -notmatch '(Test|Smoke|\.local\.cs$)' } | ForEach-Object FullName)
$compilerArgs = @('/nologo','/target:winexe','/optimize+','/platform:anycpu','/utf8output',
    ("/out:" + (Join-Path $releaseDir 'SpotifyHosts.exe')),
    ("/win32icon:" + (Join-Path $releaseDir 'app.ico')),
    ("/win32manifest:" + (Join-Path $projectDir 'app.manifest'))) + $references + $sourceFiles
& $compilerPath @compilerArgs
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать Spotify Hosts. Проверьте сообщения компилятора выше.' }
Copy-Item -LiteralPath (Join-Path $projectDir 'SpotifyHosts.config') -Destination $releaseDir -Force
Copy-Item -LiteralPath (Join-Path $projectDir 'LICENSE') -Destination $releaseDir -Force
Copy-Item -LiteralPath (Join-Path $projectDir 'README.md') -Destination $releaseDir -Force
Write-Output ('Приложение собрано' + [Environment]::NewLine + (Join-Path $releaseDir 'SpotifyHosts.exe'))
