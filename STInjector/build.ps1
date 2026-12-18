# Builds a single STInjector.exe (with the STHelper mod built in) into .\bin
# Run from anywhere: powershell -ExecutionPolicy Bypass -File "<this folder>\build.ps1" [-GameDir "<game folder>"]
param([string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Supermarket Together")
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$managed = Join-Path $GameDir "Supermarket Together_Data\Managed"
if (-not (Test-Path $managed)) { throw "Game not found at $GameDir (pass -GameDir)" }
$modOut = Join-Path $root "obj-mod"
$out = Join-Path $root "release"
New-Item -ItemType Directory -Force $modOut, $out | Out-Null

# 1) Mod: compiled with Roslyn against the game's own Mono libraries (no NuGet needed)
$sdk = (& dotnet --list-sdks | Select-Object -Last 1) -replace '^(\S+) \[(.+)\]$', '$2\$1'
$csc = Join-Path $sdk "Roslyn\bincore\csc.dll"
$refs = "mscorlib.dll","netstandard.dll","System.dll","System.Core.dll",
        "UnityEngine.CoreModule.dll","UnityEngine.IMGUIModule.dll","UnityEngine.InputLegacyModule.dll","UnityEngine.UIModule.dll","UnityEngine.PhysicsModule.dll","UnityEngine.TextRenderingModule.dll" |
        ForEach-Object { "-r:" + (Join-Path $managed $_) }
& dotnet $csc -nologo -nostdlib -noconfig -target:library -optimize+ -langversion:9 `
    "-out:$modOut\STHelper.dll" @refs (Join-Path $root "Mod\STHelper.cs") (Join-Path $root "Mod\STFeatures.cs") (Join-Path $root "Mod\STEmployees.cs") (Join-Path $root "Mod\STBuild.cs")
if ($LASTEXITCODE -ne 0) { throw "Mod build failed" }

# 2) Injector: single exe with the mod embedded, published to a staging folder first
$stage = Join-Path $root "obj-publish"
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
& dotnet publish (Join-Path $root "Injector\STInjector.csproj") -c Release -o $stage --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Injector build failed" }

# 3) Copy to release; if an old STInjector.exe is still running (file locked), write STInjector-new.exe
$target = Join-Path $out "STInjector.exe"
try { Copy-Item (Join-Path $stage "STInjector.exe") $target -Force -ErrorAction Stop }
catch {
    $target = Join-Path $out "STInjector-new.exe"
    Copy-Item (Join-Path $stage "STInjector.exe") $target -Force
    Write-Warning "STInjector.exe is in use (an old injector window is open), so the new build is STInjector-new.exe"
}
Write-Host "Built: $target (mod built in)"
