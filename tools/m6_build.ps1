# m6_build.ps1 - M6 day-1 one-shot: build APK + smoke-check device readiness.
# Prereqs (human): 1) Unity Hub license active  2) Android Build Support module installed.
# Usage:  powershell -File tools\m6_build.ps1 [-ProjectDir <dir>] [-SkipDeviceCheck]

param(
    [string]$ProjectDir = (Join-Path $PSScriptRoot "..\unity\PinchDropAR"),
    [switch]$SkipDeviceCheck,
    [string]$CandidateOutput
)

$ErrorActionPreference = "Continue"
$ProjectDir = (Resolve-Path -LiteralPath $ProjectDir).Path
$Unity = "D:\Unity\Editor\Unity.exe"
$buildDir = Join-Path $ProjectDir "Builds"
$resultFile = Join-Path $buildDir "build_result.txt"
$apk = Join-Path $buildDir "PinchDropAR.apk"
if ($CandidateOutput) {
    $apk = [System.IO.Path]::GetFullPath($CandidateOutput)
    if ($apk -eq (Join-Path $buildDir "PinchDropAR.apk") -or (Test-Path -LiteralPath $apk)) {
        throw "Candidate destination already exists or points to the legacy APK: $apk"
    }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $apk) | Out-Null
    $env:ECHOBLOOM_CANDIDATE_APK = $apk
    $resultFile = $apk + ".result.txt"
} else {
    Remove-Item Env:ECHOBLOOM_CANDIDATE_APK -ErrorAction SilentlyContinue
}

function Step($name, $ok, $msg) {
    $mark = if ($ok) { "OK " } else { "!! " }
    Write-Host ("== [{0}] {1}" -f $name, $msg) -ForegroundColor Cyan
    if (-not $ok) { Write-Host ("   !! " + $msg) -ForegroundColor Yellow }
}

# [P0] Unity editor present
if (-not (Test-Path $Unity)) { Step "P0" $false "Unity.exe not found at $Unity"; exit 1 }
Step "P0" $true "Unity editor found"

# [P1] Android Build Support module
$androidModule = "D:\Unity\Editor\Data\PlaybackEngines\AndroidPlayer"
if (-not (Test-Path $androidModule)) {
    Step "P1" $false "Android Build Support NOT installed. Fix: Unity Hub -> Installs -> 2022.3.62f3c1 -> Add modules -> Android Build Support (incl. SDK/NDK/OpenJDK)"
    exit 1
}
Step "P1" $true "Android Build Support installed"

# [P2] Leave other editors and project locks alone.
if (Get-Process Unity -ErrorAction SilentlyContinue) { throw "Close Unity before building." }

# [P3] build APK (batchmode)
# -WorkingDirectory 必须是纯 ASCII 路径：实测 Unity 会拿进程 cwd 去拼 -projectPath 的值，
# Unity 启动必须带 -WorkingDirectory "D:\Unity\tmp"：Unity 会把进程 cwd 与 -projectPath 拼接，
# 在非 ASCII cwd 下会拼出错误路径导致 "Couldn't set project path"（R257 实测）。
# 另注意：工程路径本身也必须纯 ASCII，否则 Android 构建直接
# "Invalid project path ... contains non-ASCII characters"（R259 实测，故仓库已搬到 E:\Rokid2027\EchoBloom）。
if (-not (Test-Path "D:\Unity\tmp")) { New-Item -ItemType Directory -Path "D:\Unity\tmp" -Force | Out-Null }
$logFile = [System.IO.Path]::GetFullPath((Join-Path $ProjectDir "..\..\unity\buildapk_m6.txt"))
if ($CandidateOutput) { $logFile = $apk + ".build.log" }
$argList = @("-batchmode", "-projectPath", ('"' + $ProjectDir + '"'),
             "-executeMethod", "PinchDrop.EditorTools.BuildApk.Run",
             "-quit", "-logFile", ('"' + $logFile + '"'))
# 显式校验：Start-Process 对 ArgumentList 里的 null 只给一句模糊报错，先自己查清楚
$emptyIdx = @()
for ($i = 0; $i -lt $argList.Count; $i++) { if ([string]::IsNullOrEmpty($argList[$i])) { $emptyIdx += $i } }
if ($emptyIdx.Count -gt 0) {
    Step "P3" $false ("ArgumentList 含空元素 (索引 $($emptyIdx -join ',')): PSScriptRoot='$PSScriptRoot' ProjectDir='$ProjectDir' logFile='$logFile'")
    exit 1
}
$p = Start-Process -FilePath $Unity -WorkingDirectory "D:\Unity\tmp" -WindowStyle Hidden -ArgumentList $argList -PassThru -Wait
if ($null -eq $p) { Step "P3" $false "Start-Process 返回 null"; exit 1 }
Step "P3" ($p.ExitCode -eq 0) ("BuildApk exit code: " + $p.ExitCode + " (log: " + $logFile + ")")

if ($p.ExitCode -ne 0) { exit 1 }

# [P4] build result verdict
$res = Get-Content $resultFile -Raw -ErrorAction SilentlyContinue
$resText = if ($res) { $res.Trim() } else { "<missing>" }
if ($res -and $res.TrimStart().StartsWith("OK")) {
    Step "P4" $true ("build_result.txt: " + $resText)
} else {
    Step "P4" $false ("build_result.txt not OK: " + $resText)
    exit 1
}

# [P5] APK artifact
if (-not (Test-Path $apk)) { Step "P5" $false "APK missing: $apk"; exit 1 }
Step "P5" $true ("APK ready: {0} ({1:N1} MB)" -f $apk, ((Get-Item $apk).Length / 1MB))

# [P5b] XR stereo mode pre-flight (R273)
# UGS 1.1.2 has zero stereo support (only "using UnityEngine.XR;" and XRSettings.eyeTexture*,
# no UNITY_VERTEX_OUTPUT_STEREO, matrices from mono cam.worldToCameraMatrix), while OpenXR
# defaults to SinglePassInstanced. On device both eyes then get identical geometry: no error,
# no crash, better framerate, ZERO parallax - it reads as a flat decal and makes users ill.
# That is entirely invisible in the editor, so check it here on every build and print the
# verdict together with the fix. This step never fails the build; it exists to be read.
Write-Host "== [P5b] XR stereo mode pre-flight =="
$stereoLog = Join-Path $ProjectDir "stereo_probe_result.txt"
if (Test-Path $stereoLog) {
    $modeLine = Get-Content $stereoLog | Where-Object { $_ -match '^renderMode=' } | Select-Object -First 1
    Write-Host ("   " + $modeLine)
    if ($modeLine -match 'SinglePassInstanced') {
        Write-Host "   KNOWN LIMITATION: UGS Gaussian splats have no stereo support under SinglePassInstanced."
        Write-Host "   Expect ZERO parallax on Rokid AR Studio (no error, no crash)."
        Write-Host "   Fix on device: switch OpenXR renderMode to MultiPass, or use a stereo-aware splat renderer."
        Write-Host "   Second hazard: FlipProjectionIfBackbuffer() may misjudge under XR -> image upside down."
        Write-Host "   Full analysis: docs/05 devlog R273."
    } else {
        Write-Host "   stereo mode not SinglePassInstanced (or probe missing) - no UGS stereo hazard recorded."
    }
} else {
    Write-Host "   (stereo_probe_result.txt missing; run PinchDrop.EditorTools.StereoTraceProbe.Run to refresh)"
}

# [P6] device smoke (real adb if present; otherwise prints hint)
if (-not $SkipDeviceCheck) {
    Write-Host "== [P6] device smoke =="
    $adbPath = Get-Command adb -ErrorAction SilentlyContinue
    if (-not $adbPath) {
        $adbCands = @("D:\Android\Sdk\platform-tools\adb.exe", "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe")
        foreach ($cand in $adbCands) {
            if (Test-Path $cand) { $env:PATH = "$(Split-Path $cand);$env:PATH"; $adbPath = Get-Command adb -ErrorAction SilentlyContinue; break }
        }
    }
    if ($adbPath) {
        powershell -File (Join-Path $PSScriptRoot "check_device.ps1")
    } else {
        Write-Host "   -- adb not on PATH; install platform-tools or check device manually (docs/09 S1-S9)"
    }
}

Write-Host "`nM6 BUILD SEQUENCE COMPLETE." -ForegroundColor Green
