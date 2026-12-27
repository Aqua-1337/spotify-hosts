param(
    [switch]$SkipBuild,
    [switch]$DownloadCompiler,
    [string]$BuildDirectory = 'release\package-build',
    [string]$CompilerPath
)
$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
if (-not $SkipBuild) { & (Join-Path $projectDir 'build.ps1') -OutputDirectory $BuildDirectory }
$payloadDir = Join-Path $projectDir $BuildDirectory

function New-WizardArtwork([string]$Directory) {
    # Read the full-size PNG from the same ICO used by Setup and Uninstall.
    # Icon.ToBitmap() in .NET Framework can pick a smaller frame.
    Add-Type -AssemblyName System.Drawing
    $ico = [IO.File]::ReadAllBytes((Join-Path $Directory 'app.ico'))
    $count = [BitConverter]::ToUInt16($ico, 4)
    $entry = 6
    while ($entry -lt 6 + 16 * $count -and ($ico[$entry] -ne 0 -or $ico[$entry + 1] -ne 0)) {
        $entry += 16
    }
    if ($entry -ge 6 + 16 * $count) { throw 'В app.ico нет значка 256 × 256. Запустите build.ps1 и повторите сборку.' }
    $offset = [BitConverter]::ToInt32($ico, $entry + 12)
    $length = [BitConverter]::ToInt32($ico, $entry + 8)
    $stream = [IO.MemoryStream]::new($ico, $offset, $length, $false)
    try {
        $icon = [Drawing.Bitmap]::new($stream)
        # Preserve the wizard's square header and 164:314 side panel at any DPI.
        foreach ($image in @(
            @{ Name = 'wizard-small.png'; Width = 320; Height = 320 },
            @{ Name = 'wizard-side.png'; Width = 574; Height = 1099 }
        )) {
            $canvas = [Drawing.Bitmap]::new($image.Width, $image.Height)
            $graphics = [Drawing.Graphics]::FromImage($canvas)
            try {
                $x = [int]($image.Width / 2)
                $y = [int]($image.Height / 2)
                if ($image.Width -ne $image.Height) {
                    $graphics.Clear([Drawing.Color]::FromArgb(17,20,25))
                    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
                    foreach ($radius in 160, 214, 290, 396, 540) {
                        $pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb([int](11000 / $radius),74,222,128), 2)
                        try { $graphics.DrawEllipse($pen, ($x - $radius), ($y - $radius), (2 * $radius), (2 * $radius)) }
                        finally { $pen.Dispose() }
                    }
                }
                $graphics.DrawImageUnscaled($icon, ($x - 128), ($y - 128))
                $canvas.Save((Join-Path $Directory $image.Name), [Drawing.Imaging.ImageFormat]::Png)
            } finally { $graphics.Dispose(); $canvas.Dispose() }
        }
    } finally {
        if ($icon) { $icon.Dispose() }
        $stream.Dispose()
    }
}

New-WizardArtwork $payloadDir
$versionInfo = [version][System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payloadDir 'SpotifyHosts.exe')).FileVersion
$packageVersion = '{0}.{1}.{2}' -f $versionInfo.Major, $versionInfo.Minor, $versionInfo.Build
if (-not $CompilerPath) {
    $compilerCandidates = @(
        $env:INNO_SETUP_COMPILER,
        (Join-Path $projectDir '.tools\inno-setup\compiler-7.1.1\ISCC.exe'),
        'C:\Program Files\Inno Setup 7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    $CompilerPath = $compilerCandidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
if (-not $CompilerPath -and $DownloadCompiler) {
    $toolRoot = Join-Path $projectDir '.tools\inno-setup'
    New-Item -ItemType Directory -Path $toolRoot -Force | Out-Null
    $toolInstaller = Join-Path $toolRoot 'innosetup-7.1.1-x64.exe'
    $release = Invoke-RestMethod -Uri 'https://api.github.com/repos/jrsoftware/issrc/releases/tags/is-7_1_1' -Headers @{ 'User-Agent'='SpotifyHosts-Build' } -TimeoutSec 30
    $asset = $release.assets | Where-Object { $_.name -eq 'innosetup-7.1.1-x64.exe' } | Select-Object -First 1
    if (-not $asset) { throw 'В релизе Inno Setup нет файла innosetup-7.1.1-x64.exe. Укажите путь к ISCC.exe через -CompilerPath.' }
    if (-not (Test-Path -LiteralPath $toolInstaller)) {
        Invoke-WebRequest -UseBasicParsing -Uri $asset.browser_download_url -OutFile $toolInstaller -TimeoutSec 90
    }
    $digest = 'sha256:' + (Get-FileHash -LiteralPath $toolInstaller -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($digest -ne $asset.digest -or (Get-AuthenticodeSignature -LiteralPath $toolInstaller).Status -ne 'Valid') {
        throw 'Не удалось подтвердить контрольную сумму или цифровую подпись установщика Inno Setup. Сборка остановлена.'
    }
    $portableDir = Join-Path $toolRoot 'compiler-7.1.1'
    $toolArguments = @('/PORTABLE=1','/CURRENTUSER','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/TASKS=',('/DIR="' + $portableDir + '"'))
    $toolProcess = Start-Process -FilePath $toolInstaller -ArgumentList $toolArguments -WindowStyle Hidden -Wait -PassThru
    if ($toolProcess.ExitCode -ne 0) { throw 'Не удалось подготовить Inno Setup в папке проекта. Укажите путь к ISCC.exe через -CompilerPath.' }
    $CompilerPath = Join-Path $portableDir 'ISCC.exe'
}
if (-not $CompilerPath -or -not (Test-Path -LiteralPath $CompilerPath)) { throw 'Запустите скрипт с параметром -DownloadCompiler или укажите путь к ISCC.exe через -CompilerPath.' }
$outputDir = Join-Path (Join-Path $projectDir 'dist') $packageVersion
& $CompilerPath ("/DPayloadDir=$payloadDir") ("/DOutputDir=$outputDir") ("/DAppVersion=$packageVersion") (Join-Path $projectDir 'installer\SpotifyHosts.iss')
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать установщик Spotify Hosts. Проверьте сообщения Inno Setup выше.' }
$setupPath = Join-Path $outputDir ('SpotifyHosts-' + $packageVersion + '-Setup.exe')
if ($env:GITHUB_OUTPUT) {
    [System.IO.File]::AppendAllText($env:GITHUB_OUTPUT,
        'setup_path=' + $setupPath + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false)))
}
Write-Output ('Установщик готов' + [Environment]::NewLine + $setupPath)
