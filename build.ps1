param([string]$OutputDirectory = 'release', [string]$SnapshotDirectory)

$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
$compilerPath = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compilerPath)) { throw 'Не найден компилятор C#. Установите .NET Framework 4.8 или новее.' }
$releaseDir = Join-Path $projectDir $OutputDirectory
New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
Add-Type -AssemblyName System.Drawing
$iconBitmap = New-Object System.Drawing.Bitmap 32,32
$iconGraphics = [System.Drawing.Graphics]::FromImage($iconBitmap)
$iconGraphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$iconGraphics.Clear([System.Drawing.Color]::Transparent)
$iconBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(24,29,35))
$iconPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(74,222,128)),2.5
$iconDot = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(74,222,128))
$iconGraphics.FillEllipse($iconBrush,1,1,30,30)
$iconGraphics.DrawArc($iconPen,7,7,18,15,205,130)
$iconGraphics.DrawArc($iconPen,10,12,12,10,205,130)
$iconGraphics.FillEllipse($iconDot,14,21,4,4)
$appIcon = [System.Drawing.Icon]::FromHandle($iconBitmap.GetHicon())
$iconFile = [System.IO.File]::Create((Join-Path $releaseDir 'app.ico'))
$appIcon.Save($iconFile)
$iconFile.Dispose()
$iconGraphics.Dispose()
$iconBrush.Dispose()
$iconPen.Dispose()
$iconDot.Dispose()
$iconBitmap.Dispose()
$references = @('/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Runtime.Serialization.dll','/r:System.Configuration.dll','/r:Microsoft.CSharp.dll')
$sourceFiles = @(Get-ChildItem -LiteralPath (Join-Path $projectDir 'src') -Filter '*.cs' | ForEach-Object FullName)
$compilerArgs = @('/nologo','/target:winexe','/optimize+','/platform:anycpu','/utf8output',
    ("/out:" + (Join-Path $releaseDir 'SpotifyHosts.exe')),
    ("/win32icon:" + (Join-Path $releaseDir 'app.ico')),
    ("/win32manifest:" + (Join-Path $projectDir 'app.manifest'))) + $references + $sourceFiles
& $compilerPath @compilerArgs
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать Spotify Hosts. Проверьте сообщения компилятора выше.' }
Copy-Item -LiteralPath (Join-Path $projectDir 'SpotifyHosts.config') -Destination $releaseDir -Force
Copy-Item -LiteralPath (Join-Path $projectDir 'LICENSE') -Destination $releaseDir -Force
Copy-Item -LiteralPath (Join-Path $projectDir 'README.md') -Destination $releaseDir -Force
$testArgs = @('/nologo','/target:exe','/optimize+','/utf8output',
    ("/out:" + (Join-Path $releaseDir 'CoreTests.exe'))) + $references +
    @((Join-Path $projectDir 'src\Core.cs'), (Join-Path $projectDir 'src\Catalog.cs'),
    (Join-Path $projectDir 'src\ActivityLog.cs'),
    (Join-Path $projectDir 'src\UiText.cs'),
    (Join-Path $projectDir 'src\DnsSources.cs'), (Join-Path $projectDir 'src\CoverRouting.cs'),
    (Join-Path $projectDir 'src\SourceSpec.cs'), (Join-Path $projectDir 'src\SearchRounds.cs'),
    (Join-Path $projectDir 'src\CheckSession.cs'), (Join-Path $projectDir 'src\CurrentRoute.cs'),
    (Join-Path $projectDir 'src\InstallLayout.cs'), (Join-Path $projectDir 'tests\CoreTests.cs'))
& $compilerPath @testArgs
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать тесты логики. Проверьте сообщения компилятора выше.' }
& (Join-Path $releaseDir 'CoreTests.exe')
if ($LASTEXITCODE -ne 0) { throw 'Тесты логики завершились с ошибкой. Подробности выше.' }
$layoutArgs = @('/nologo','/target:exe','/optimize+','/platform:anycpu','/utf8output','/main:LayoutTests',
    ("/out:" + (Join-Path $releaseDir 'LayoutTests.exe')),
    ("/win32manifest:" + (Join-Path $projectDir 'app.manifest'))) + $references + $sourceFiles +
    @((Join-Path $projectDir 'tests\LayoutTests.cs'))
& $compilerPath @layoutArgs
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать тесты интерфейса. Проверьте сообщения компилятора выше.' }
$layoutOptions = @()
if ($SnapshotDirectory) { $layoutOptions = @('--snapshots', $SnapshotDirectory) }
& (Join-Path $releaseDir 'LayoutTests.exe') @layoutOptions
if ($LASTEXITCODE -ne 0) { throw 'Тесты интерфейса завершились с ошибкой. Подробности выше.' }
Write-Output ('Приложение собрано' + [Environment]::NewLine + (Join-Path $releaseDir 'SpotifyHosts.exe'))
