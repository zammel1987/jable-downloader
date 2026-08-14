[CmdletBinding()]
param(
    [switch]$RunSelfTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$hostRoot = Split-Path -Parent $PSScriptRoot
$sourceRoot = Join-Path $hostRoot 'src'
$outputRoot = Join-Path $hostRoot 'bin'
$outputPath = Join-Path $outputRoot 'JableDownload.NativeHost.exe'
$frameworkRoot = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compilerPath = Join-Path $frameworkRoot 'csc.exe'
$webExtensionsPath = Join-Path $frameworkRoot 'System.Web.Extensions.dll'

if (-not (Test-Path -LiteralPath $compilerPath -PathType Leaf)) {
    throw 'Windows .NET Framework x64 C# compiler was not found.'
}
if (-not (Test-Path -LiteralPath $webExtensionsPath -PathType Leaf)) {
    throw 'System.Web.Extensions.dll was not found.'
}

New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
$sources = Get-ChildItem -LiteralPath $sourceRoot -Filter '*.cs' -File |
    Sort-Object Name |
    Select-Object -ExpandProperty FullName
if ($sources.Count -eq 0) {
    throw 'No Native Host source files were found.'
}

$compilerArguments = @(
    '/nologo',
    '/target:exe',
    '/platform:x64',
    '/optimize+',
    '/checked+',
    '/warn:4',
    '/langversion:5',
    '/codepage:65001',
    "/out:$outputPath",
    "/reference:$webExtensionsPath"
) + $sources

& $compilerPath $compilerArguments
if ($LASTEXITCODE -ne 0) {
    throw "Native Host compilation failed with exit code $LASTEXITCODE."
}

if ($RunSelfTest) {
    & $outputPath '--self-test'
    if ($LASTEXITCODE -ne 0) {
        throw "Native Host self-test failed with exit code $LASTEXITCODE."
    }
}

Write-Output "Native Host built at: $outputPath"
