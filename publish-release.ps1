param(
    [Parameter(Mandatory = $true)]
    [string]$VersionTag,                 # 예: "V100", "V101", "V102"

    [string]$NumericVersion = "1.0.0.0", # exe 파일 속성(4자리 숫자)
    [string]$OutputRoot = ".\release",

    # 코드 서명 옵션 (미지정 시 서명 단계만 건너뛰고 기존과 동일하게 배포본 생성)
    [string]$PfxPath = "",
    [string]$PfxPassword = "",
    [string]$CertThumbprint = "",
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"

$ProjectFile = ".\VoiceBalabolka.csproj"
$PubProfile  = ".\Properties\PublishProfiles\FolderProfile.pubxml"
$ZipName     = "VoiceBalabolka$VersionTag.zip"
$StageDir    = Join-Path $OutputRoot "stage_$VersionTag"
$ZipPath     = Join-Path $OutputRoot $ZipName

# NuGet restore는 <Version>에 SemVer(예: 1.0.0) 형식만 허용
$Parts  = $NumericVersion -split '\.'
$SemVer = if ($Parts.Count -ge 3) { "$($Parts[0]).$($Parts[1]).$($Parts[2])" } else { "1.0.0" }

# VersionTag(예: V101b, V102)를 릴리즈 노트 표기(예: v1.0.1b, v1.0.2)로 변환
$DisplayVersion = if ($VersionTag -match '^[Vv](\d)(\d)(\d)([A-Za-z0-9._-]*)$') {
    "v$($Matches[1]).$($Matches[2]).$($Matches[3])$($Matches[4])"
} elseif ($VersionTag -match '^[Vv]?(\d+\.\d+\.\d+[A-Za-z0-9._-]*)$') {
    "v$($Matches[1])"
} else {
    $VersionTag
}

function Resolve-SignToolPath {
    $cmd = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $sdkRoot = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    if (Test-Path $sdkRoot) {
        $found = Get-ChildItem -Path $sdkRoot -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
                 Where-Object { $_.FullName -match "\\x64\\" } |
                 Sort-Object FullName -Descending |
                 Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    return $null
}

function Invoke-AuthenticodeSign {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetFile
    )

    if ([string]::IsNullOrWhiteSpace($PfxPath) -and [string]::IsNullOrWhiteSpace($CertThumbprint)) {
        return $false
    }

    $signTool = Resolve-SignToolPath
    if (-not $signTool) {
        Write-Warning "signtool.exe를 찾을 수 없어 코드 서명을 건너뛰었습니다: $TargetFile"
        return $false
    }

    if (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        if (-not (Test-Path $PfxPath)) {
            throw "인증서(PFX) 파일을 찾을 수 없습니다: $PfxPath"
        }
        & $signTool sign /fd SHA256 /f $PfxPath /p $PfxPassword /tr $TimestampUrl /td SHA256 $TargetFile
    } else {
        & $signTool sign /fd SHA256 /sha1 $CertThumbprint /tr $TimestampUrl /td SHA256 $TargetFile
    }

    if ($LASTEXITCODE -ne 0) {
        throw "signtool 서명 실패 (종료 코드: $LASTEXITCODE): $TargetFile"
    }

    & $signTool verify /pa /v $TargetFile | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "signtool 서명 검증 실패: $TargetFile"
    }

    Write-Host "[완료] Authenticode 서명 및 검증 완료: $TargetFile" -ForegroundColor Green
    return $true
}

# 스테이지 폴더 내 실행 중인 프로세스가 DLL(System.Speech.dll 등)을 잠그지 않도록 사전 종료
Get-Process -Name "VoiceBalabolka" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
if (Test-Path $ZipPath)  { Remove-Item $ZipPath -Force }
New-Item -ItemType Directory -Path $StageDir -Force | Out-Null

Write-Host "[1/6] dotnet publish 실행 중 (VoiceBalabolka.exe / $VersionTag)..." -ForegroundColor Cyan

$StageFullPath = (Resolve-Path $StageDir).Path
if (Test-Path $PubProfile) {
    dotnet publish $ProjectFile `
        -c Release `
        -p:PublishProfile="$PubProfile" `
        -p:PublishDir="$StageFullPath\" `
        -p:Version="$SemVer" `
        -p:AssemblyVersion="$NumericVersion" `
        -p:FileVersion="$NumericVersion" `
        -p:InformationalVersion="$VersionTag"
} else {
    dotnet publish $ProjectFile `
        -c Release `
        -r win-x64 `
        --self-contained false `
        -p:PublishSingleFile=false `
        -o "$StageFullPath" `
        -p:Version="$SemVer" `
        -p:AssemblyVersion="$NumericVersion" `
        -p:FileVersion="$NumericVersion" `
        -p:InformationalVersion="$VersionTag"
}

if ($LASTEXITCODE -ne 0) { throw "dotnet publish 실패" }

Write-Host "[2/6] 불필요한 개발/중복 리소스 정리 중..." -ForegroundColor Cyan
Get-ChildItem $StageDir -Include *.pdb, *.xml -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# 테마/언어는 EmbeddedResource로 내장되어 첫 실행 시 자동 추출되므로 배포본에서 중복 제거
Remove-Item (Join-Path $StageDir "theme") -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $StageDir "Languages") -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $StageDir "Config\Themes") -Recurse -Force -ErrorAction SilentlyContinue
$ConfigDir = Join-Path $StageDir "Config"
if ((Test-Path $ConfigDir) -and -not (Get-ChildItem $ConfigDir -Force)) {
    Remove-Item $ConfigDir -Force
}

Write-Host "[3/6] 실행 파일 코드 서명 확인 중..." -ForegroundColor Cyan
$StagedExe = Join-Path $StageDir "VoiceBalabolka.exe"
if (-not (Test-Path $StagedExe)) {
    throw "퍼블리시 결과에 VoiceBalabolka.exe가 없습니다: $StagedExe"
}
$ExeSigned = Invoke-AuthenticodeSign -TargetFile $StagedExe
if (-not $ExeSigned -and [string]::IsNullOrWhiteSpace($PfxPath) -and [string]::IsNullOrWhiteSpace($CertThumbprint)) {
    Write-Host "[안내] 인증서 인자(-PfxPath / -CertThumbprint)가 미지정되어 서명 단계를 건너뛰었습니다." -ForegroundColor Yellow
}

Write-Host "[4/6] ZIP 압축 중: $ZipPath" -ForegroundColor Cyan
Compress-Archive -Path "$StageDir\*" -DestinationPath $ZipPath -CompressionLevel Optimal

Write-Host "[5/6] SHA-256 해시 계산 및 .sha256 파일 생성 중..." -ForegroundColor Green
$Hash = (Get-FileHash $ZipPath -Algorithm SHA256).Hash.ToLower()
$Sha256Path = "$ZipPath.sha256"
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($Sha256Path, "$Hash  $ZipName`n", $Utf8NoBom)

$ScriptRoot = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }

foreach ($readmeFile in @("README.md", "README.en.md")) {
    $ReadmePath = Join-Path $ScriptRoot $readmeFile
    if (Test-Path $ReadmePath) {
        $ReadmeText = [System.IO.File]::ReadAllText($ReadmePath, $Utf8NoBom)

        $ReadmeText = [regex]::Replace($ReadmeText, '(?m)^# VoiceBalabolka(?:\s*\([^)]*\))?[^\S\r\n]*(?=\r?$)', "# VoiceBalabolka ($VersionTag)")
        $ReadmeText = [regex]::Replace($ReadmeText, '(?m)^([-*]\s+)\*\*(Release Archive|배포 아카이브):\*\*[^\r\n]*(?=\r?$)', "`$1**`$2:** ``$ZipName``")
        $ReadmeText = [regex]::Replace($ReadmeText, '(?m)^([-*]\s+)\*\*SHA-256 \([^)]*\):\*\*[^\r\n]*(?=\r?$)', "`$1**SHA-256 (``$ZipName``):** ``$Hash``")
        $ReadmeText = [regex]::Replace($ReadmeText, '(?m)^([-*]\s+)\*\*(VirusTotal Report|VirusTotal 검사 결과):\*\*[^\r\n]*(?=\r?$)', "`$1**`$2:** https://www.virustotal.com/gui/file/$Hash")
        $ReadmeText = [regex]::Replace($ReadmeText, 'VoiceBalabolka[A-Za-z0-9_.-]*\.zip', $ZipName)

        [System.IO.File]::WriteAllText($ReadmePath, $ReadmeText, $Utf8NoBom)
        Write-Host "[완료] $readmeFile 버전($VersionTag) 및 SHA-256 해시 자동 업데이트 완료" -ForegroundColor Green
    }
}

foreach ($rnFile in @("RELEASE_NOTES.md", "RELEASE_NOTES.en.md")) {
    $ReleaseNotesPath = Join-Path $ScriptRoot $rnFile
    if (Test-Path $ReleaseNotesPath) {
        $RnText = [System.IO.File]::ReadAllText($ReleaseNotesPath, $Utf8NoBom)

        $RnText = [regex]::Replace($RnText, '(?m)^## VoiceBalabolka(?:\s+v?[A-Za-z0-9._-]+)?[^\S\r\n]*(?=\r?$)', "## VoiceBalabolka $DisplayVersion")
        $RnText = [regex]::Replace($RnText, '(?m)^([-*]\s+)\*\*(배포 아카이브|Release Archive):\*\*[^\r\n]*(?=\r?$)', "`$1**`$2:** ``$ZipName``")
        $RnText = [regex]::Replace($RnText, '(?m)^([-*]\s+)\*\*SHA-256:\*\*[^\r\n]*(?=\r?$)', "`$1**SHA-256:** ``$Hash``")
        $RnText = [regex]::Replace($RnText, 'https://www\.virustotal\.com/gui/file/[^)\s]+', "https://www.virustotal.com/gui/file/$Hash")
        $RnText = [regex]::Replace($RnText, 'VoiceBalabolka[A-Za-z0-9_.-]*\.zip', $ZipName)

        [System.IO.File]::WriteAllText($ReleaseNotesPath, $RnText, $Utf8NoBom)
        Write-Host "[완료] $rnFile 버전($DisplayVersion / $ZipName) 및 SHA-256 해시 자동 업데이트 완료" -ForegroundColor Green
    }
}

Write-Host "[6/6] Inno Setup 설치 프로그램 생성 확인 중..." -ForegroundColor Cyan
$IssPath = Join-Path $ScriptRoot "VoiceBalabolka.iss"
$SetupExePath = Join-Path $OutputRoot "VoiceBalabolkaSetup_$VersionTag.exe"
$SetupHash = ""
$SetupSigned = $false

if (Test-Path $IssPath) {
    $IssText = [System.IO.File]::ReadAllText($IssPath, $Utf8NoBom)
    $IssText = [regex]::Replace($IssText, '(?m)^(\s*#define\s+VersionTag\s+)"[^"]*"', "`$1`"$VersionTag`"")
    $IssText = [regex]::Replace($IssText, '(?m)^(\s*#define\s+AppVer\s+)"[^"]*"', "`$1`"$SemVer`"")
    [System.IO.File]::WriteAllText($IssPath, $IssText, $Utf8NoBom)
    Write-Host "[완료] VoiceBalabolka.iss 버전($VersionTag / $SemVer) 자동 동기화 완료" -ForegroundColor Green

    $IsccCmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    $IsccCandidates = @(
        if ($IsccCmd) { $IsccCmd.Source },
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:LocalAppData "Programs\Inno Setup 6\ISCC.exe")
    ) | Where-Object { $_ -and (Test-Path $_) }

    $IsccExe = $IsccCandidates | Select-Object -First 1
    if ($IsccExe) {
        if (Test-Path $SetupExePath) { Remove-Item $SetupExePath -Force }
        & $IsccExe "/DVersionTag=$VersionTag" "/DAppVer=$SemVer" $IssPath
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup 빌드 실패" }
        if (Test-Path $SetupExePath) {
            $SetupSigned = Invoke-AuthenticodeSign -TargetFile $SetupExePath
            $SetupHash = (Get-FileHash $SetupExePath -Algorithm SHA256).Hash.ToLower()
            Write-Host "[완료] 설치 프로그램 생성: $SetupExePath" -ForegroundColor Green
        }
    } else {
        Write-Host "[안내] Inno Setup 6 (ISCC.exe)가 설치되어 있지 않아 설치 파일 생성을 건너뛰었습니다." -ForegroundColor Yellow
    }
} else {
    Write-Host "[안내] VoiceBalabolka.iss 파일이 없어 포터블 ZIP만 생성했습니다." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "========================================" -ForegroundColor Yellow
Write-Host " 실행 파일 : VoiceBalabolka.exe (서명: $ExeSigned)"
Write-Host " 배포 ZIP  : $ZipPath"
Write-Host " ZIP SHA256: $Hash"
Write-Host " VirusTotal: https://www.virustotal.com/gui/file/$Hash"
if ($SetupHash) {
    Write-Host " 설치 EXE  : $SetupExePath (서명: $SetupSigned)"
    Write-Host " EXE SHA256: $SetupHash"
}
Write-Host "========================================" -ForegroundColor Yellow
