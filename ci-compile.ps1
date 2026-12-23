# Compiles DriveMonitor.exe on a clean Windows runner.
#
# The in-box csc.exe (v4.0.30319) only understands C# 5, so the build uses the
# Roslyn compiler shipped with a .NET SDK. On a fresh GitHub runner the .NET
# Framework reference assemblies are missing, so they are restored here from the
# official Microsoft.NETFramework.ReferenceAssemblies.net48 NuGet package.
# Locally (where C:\Windows\Microsoft.NET\Framework64\v4.0.30319 exists) the
# script simply uses the in-box assemblies and skips the download.

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$refDir = Join-Path $root 'ref48'

# --- locate Roslyn csc.dll from the newest installed .NET SDK ---
$sdkRoot = 'C:\Program Files\dotnet\sdk'
$csc = $null
if (Test-Path $sdkRoot) {
    $csc = Get-ChildItem -Path $sdkRoot -Directory |
        Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
}
if (-not $csc) { throw "Roslyn csc.dll not found under $sdkRoot" }
Write-Host "Compiler: $csc"

# --- pick reference assemblies ---
$fwDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path (Join-Path $fwDir 'mscorlib.dll'))) {
    Write-Host '.NET Framework reference assemblies not found locally, restoring from NuGet...'
    if (Test-Path $refDir) { Remove-Item -Recurse -Force $refDir }
    New-Item -ItemType Directory -Path $refDir | Out-Null
    $pkg = Join-Path $refDir 'pkg.zip'
    Invoke-WebRequest -UseBasicParsing `
        -Uri 'https://www.nuget.org/api/v2/package/Microsoft.NETFramework.ReferenceAssemblies.net48/1.0.3' `
        -OutFile $pkg
    Expand-Archive -LiteralPath $pkg -DestinationPath (Join-Path $refDir 'x')
    $fwDir = Join-Path $refDir 'x\build\.NETFramework\v4.8'
    if (-not (Test-Path (Join-Path $fwDir 'mscorlib.dll'))) {
        throw "reference assemblies missing after restore: $fwDir"
    }
    Write-Host "Reference assemblies: $fwDir"
} else {
    Write-Host "Reference assemblies: $fwDir"
}

# --- build a response file with absolute source paths ---
$srcDir = Join-Path $root 'src'
$sources = Get-ChildItem -Path $srcDir -Filter '*.cs' | ForEach-Object { $_.FullName }
if (-not $sources) { throw "no .cs files found in $srcDir" }
$rsp = Join-Path $root 'ci-sources.rsp'
Set-Content -LiteralPath $rsp -Value $sources -Encoding UTF8

# --- compile ---
$out = Join-Path $root 'DriveMonitor.exe'
$manifest = Join-Path $srcDir 'app.manifest'
$refs = @(
    'mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.Drawing.dll',
    'System.Windows.Forms.dll', 'System.Management.dll', 'System.Web.Extensions.dll'
) | ForEach-Object { "-r:`"$fwDir\$_`"" }

$argList = @(
    $csc,
    '-nologo', '-utf8output', '-nostdlib+', '-noconfig',
    '-target:winexe', '-platform:x64',
    "-win32manifest:`"$manifest`"",
    "-out:`"$out`""
) + $refs + "@$rsp"

& dotnet @argList
if ($LASTEXITCODE -ne 0) { throw "compilation failed with exit code $LASTEXITCODE" }
if (-not (Test-Path $out)) { throw "compiler reported success but $out was not produced" }
Write-Host "OK: $out"