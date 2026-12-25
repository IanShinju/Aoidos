param(
    [switch]$FrameworkDependent,
    [switch]$CreateDesktopShortcut
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$distRoot = Join-Path $repoRoot "dist"
$outDir = Join-Path $distRoot "Aoidos-win-x64"
$helperTmp = Join-Path $distRoot "_helper_tmp"
$zipPath = Join-Path $distRoot "Aoidos-win-x64.zip"

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "Building Aoidos portable Windows x64 package (SelfContained=$selfContained)..." -ForegroundColor Cyan

if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
if (Test-Path $helperTmp) { Remove-Item -Recurse -Force $helperTmp }
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
New-Item -ItemType Directory -Force $outDir, $helperTmp | Out-Null

# 1. Publish main native Aoidos.exe (single-file)
dotnet publish (Join-Path $repoRoot "src\Aoidos.Desktop\Aoidos.Desktop.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $outDir

if ($LASTEXITCODE -ne 0) { throw "Failed to publish Aoidos.Desktop" }

# 2. Publish disposable Aoidos.AuthHelper.exe (runs only during Google Sign-In)
dotnet publish (Join-Path $repoRoot "src\Aoidos.AuthHelper\Aoidos.AuthHelper.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $helperTmp

if ($LASTEXITCODE -ne 0) { throw "Failed to publish Aoidos.AuthHelper" }

# Copy AuthHelper executable (and WebView2Loader.dll if present) alongside Aoidos.exe
Copy-Item (Join-Path $helperTmp "Aoidos.AuthHelper.exe") $outDir -Force
$loader = Join-Path $helperTmp "WebView2Loader.dll"
if (Test-Path $loader) {
    Copy-Item $loader $outDir -Force
}
Remove-Item -Recurse -Force $helperTmp

# 3. Bundle portable ZIP for GitHub Releases
Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zipPath -CompressionLevel Optimal

# 4. Optional: Build 1-click Windows Setup installer (.exe) if Inno Setup 6 is installed
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

$setupPath = Join-Path $distRoot "Aoidos-Setup-win-x64.exe"
if ($iscc) {
    & $iscc "/DSourceDir=$outDir" "/DOutputDir=$distRoot" (Join-Path $repoRoot "installer\Aoidos.iss") | Out-Null
}

$exePath = Join-Path $outDir "Aoidos.exe"
$exeMb = [math]::Round((Get-Item $exePath).Length / 1MB, 1)
$zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)

Write-Host ""
Write-Host "Package ready!" -ForegroundColor Green
Write-Host "  Executable : $exePath ($exeMb MB)"
Write-Host "  GitHub ZIP : $zipPath ($zipMb MB)"
if (Test-Path $setupPath) {
    $setupMb = [math]::Round((Get-Item $setupPath).Length / 1MB, 1)
    Write-Host "  Installer  : $setupPath ($setupMb MB)" -ForegroundColor Green
}

if ($CreateDesktopShortcut) {
    $desktop = [Environment]::GetFolderPath("Desktop")
    $lnkPath = Join-Path $desktop "Aoidos.lnk"
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($lnkPath)
    $shortcut.TargetPath = $exePath
    $shortcut.WorkingDirectory = $outDir
    $shortcut.IconLocation = "$exePath,0"
    $shortcut.Description = "Aoidos — Native Minimalist Music Player"
    $shortcut.Save()
    Write-Host "  Shortcut   : $lnkPath" -ForegroundColor Green
}
