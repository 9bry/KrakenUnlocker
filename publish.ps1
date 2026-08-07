param(
    [switch]$SkipBuild,
    [switch]$SkipObfuscate
)

$ErrorActionPreference = "Stop"
$projectDir = $PSScriptRoot
$outputDir = "$projectDir\publish_test"
$obfDir = "$projectDir\obfuscated"
$confuserEx = "$projectDir\tools\ConfuserEx2\Confuser.CLI.exe"
$releaseDir = "$projectDir\release"

Write-Host "=== KrakenXboxUnlocker Build Pipeline ===" -ForegroundColor Cyan

# Step 1: Clean
if (Test-Path $outputDir) { Remove-Item $outputDir -Recurse -Force }
if (Test-Path $obfDir) { Remove-Item $obfDir -Recurse -Force }

# Step 2: Publish (folder output, not single-file)
if (-not $SkipBuild) {
    Write-Host "`n[1/5] Publishing..." -ForegroundColor Yellow
    dotnet publish "$projectDir\KrakenUnlocker\KrakenUnlocker.csproj" `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=false `
        -p:PublishTrimmed=false `
        -o $outputDir
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }
    Write-Host "  Published to $outputDir" -ForegroundColor Green

    # Patch the exe icon (dotnet publish doesn't always embed ApplicationIcon for self-contained builds)
    $iconPatcherCs = "$env:TEMP\SetIcon_$(Get-Random).cs"
    $iconPatcherExe = "$env:TEMP\SetIcon_$(Get-Random).exe"
    @'
using System;
using System.IO;
using System.Runtime.InteropServices;
class P {
    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    static extern IntPtr BeginUpdateResource(string f, bool d);
    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    static extern bool UpdateResource(IntPtr h, string t, string n, ushort l, byte[] d, uint c);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool EndUpdateResource(IntPtr h, bool d);
    static void Main(string[] a) {
        var d = File.ReadAllBytes(a[1]);
        var h = BeginUpdateResource(a[0], false);
        if (h == IntPtr.Zero) { Console.WriteLine("BeginUpdateResource failed"); return; }
        var ok = UpdateResource(h, "Icon", "MAINICON", 0, d, (uint)d.Length);
        EndUpdateResource(h, !ok);
        Console.WriteLine(ok ? "Icon patched" : "UpdateResource failed");
    }
}
'@ | Set-Content $iconPatcherCs -Encoding UTF8
    & "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:$iconPatcherExe $iconPatcherCs 2>&1 | Out-Null
    if (Test-Path $iconPatcherExe) {
        & $iconPatcherExe "$outputDir\KrakenXboxUnlocker.exe" "$projectDir\KrakenUnlocker\Kraken.ico" 2>&1
        Remove-Item $iconPatcherCs, $iconPatcherExe -ErrorAction SilentlyContinue
    }
}

# Step 3: Obfuscate
if (-not $SkipObfuscate) {
    Write-Host "`n[2/5] Obfuscating with ConfuserEx2..." -ForegroundColor Yellow
    if (!(Test-Path $confuserEx)) { throw "ConfuserEx2 CLI not found at $confuserEx" }

    & $confuserEx -n -o="$obfDir" "$outputDir\KrakenXboxUnlocker.dll" 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Obfuscation failed" }

    # Replace original DLL with obfuscated version
    Copy-Item "$obfDir\KrakenXboxUnlocker.dll" "$outputDir\KrakenXboxUnlocker.dll" -Force
    Write-Host "  Obfuscated DLL applied" -ForegroundColor Green
}

# Step 4: Generate SHA256 hash of the DLL (IntegrityService compares this at runtime)
$dllPath = "$outputDir\KrakenXboxUnlocker.dll"
if (Test-Path $dllPath) {
    Write-Host "`n[3/5] Generating SHA256 hash..." -ForegroundColor Yellow
    $hash = (Get-FileHash $dllPath -Algorithm SHA256).Hash.ToLower()
    $hashFile = "$releaseDir\KrakenXboxUnlocker.dll.sha256"
    Set-Content -Path $hashFile -Value $hash -NoNewline
    Write-Host "  Hash: $hash" -ForegroundColor Green
}

# Step 5: Copy to release directory
Write-Host "`n[4/5] Copying to release directory..." -ForegroundColor Yellow
if (!(Test-Path $releaseDir)) { New-Item -ItemType Directory -Path $releaseDir -Force }
Copy-Item "$outputDir\KrakenXboxUnlocker.exe" "$releaseDir\" -Force
Copy-Item "$outputDir\KrakenXboxUnlocker.dll" "$releaseDir\" -Force

# Step 6: Zip for distribution
Write-Host "`n[5/5] Creating distribution zip..." -ForegroundColor Yellow
$zipPath = "$releaseDir\KrakenXboxUnlocker.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

# Copy publish output into a named folder, then zip it
$zipSourceDir = "$releaseDir\dist"
if (Test-Path $zipSourceDir) { Remove-Item $zipSourceDir -Recurse -Force }
$innerDir = "$zipSourceDir\KrakenXboxUnlocker"
Copy-Item $outputDir $innerDir -Recurse

Compress-Archive -Path "$zipSourceDir\KrakenXboxUnlocker" -DestinationPath $zipPath -Force
Remove-Item $zipSourceDir -Recurse -Force

Write-Host "  Zip created: $zipPath" -ForegroundColor Green

Write-Host "`n=== Build Complete ===" -ForegroundColor Cyan
Write-Host "Release: $releaseDir\"
Write-Host "Zip: $zipPath"
