param(
    [Parameter(Mandatory)][string]$CandidateOutput,
    [string]$ProjectDir
)
$ErrorActionPreference = 'Stop'
if (-not $ProjectDir) { $ProjectDir = Join-Path $PSScriptRoot '..\unity\PinchDropAR' }
$project = (Resolve-Path -LiteralPath $ProjectDir).Path
$apk = [IO.Path]::GetFullPath($CandidateOutput)
if ("$project$apk" -match '[^\x20-\x7E]') { throw 'Use an ASCII-only project and output path.' }
$temp = Join-Path (Split-Path -Parent $apk) ('build-temp-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $temp | Out-Null
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
try {
    $env:TEMP = $temp
    $env:TMP = $temp
    powershell -NoProfile -File (Join-Path $PSScriptRoot 'm6_build.ps1') -ProjectDir $project -CandidateOutput $apk -SkipDeviceCheck
    if ($LASTEXITCODE -ne 0) { throw "Unity build failed. See $apk.build.log" }
    $errors = Select-String -LiteralPath "$apk.build.log" -Pattern 'error CS\d+|Shader error in|BUILD FAILED|Failed to resolve packages|BuildFailedException'
    if ($errors) { throw "Build log contains errors. See $apk.build.log" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($apk)
    try {
        foreach ($library in 'librokid_openxr_api.so','libyuv.so','libUnityOpenXR.so','libopenxr_loader.so','libil2cpp.so') {
            if ($null -eq $archive.GetEntry("lib/arm64-v8a/$library")) {
                throw "APK misses the required ARM64 library $library"
            }
        }
    } finally {
        $archive.Dispose()
    }
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
