<#
  UsbBackup v1.1 빌드/패키징 스크립트 (Windows PowerShell 5.1 호환, WPF GUI 포함)

  사용 예:
    .\build.ps1                         # 단일 exe (win-x64)
    .\build.ps1 -Mode Folder            # 폴더형(onedir) : 백신 오탐이 더 적음
    .\build.ps1 -Arch x86               # 32비트 구형 PC 용
    .\build.ps1 -Mode Folder -CopyTo E: # 빌드 후 USB(E:)\UsbBackup 으로 복사

  필요: .NET 8 SDK (빌드 PC 에만). 실행 PC 에는 아무것도 설치할 필요 없음.
#>
param(
    [ValidateSet('Single', 'Folder')] [string]$Mode = 'Single',
    [ValidateSet('x64', 'x86')]       [string]$Arch = 'x64',
    [string]$CopyTo = ''
)

$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\UsbBackup\UsbBackup.csproj'
$rid     = "win-$Arch"
$outDir  = Join-Path $root "dist\UsbBackup_$($Mode)_$Arch"

# .NET SDK 확인
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host '[오류] .NET 8 SDK 가 없습니다. 설치: winget install Microsoft.DotNet.SDK.8' -ForegroundColor Red
    exit 1
}

if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }

# 공통 옵션: self-contained (런타임 미설치 PC 에서 실행), 디버그 심볼 제외
$publishArgs = @('publish', $project, '-c', 'Release', '-r', $rid,
                 '--self-contained', 'true', '-p:DebugType=none', '-o', $outDir)

if ($Mode -eq 'Single') {
    # 단일 exe: USB 에 파일 하나만 넣으면 됨
    #  - IncludeNativeLibrariesForSelfExtract : WPF 네이티브 DLL 까지 exe 안에 포함
    #  - EnableCompressionInSingleFile        : WPF 포함 시 160MB → 약 70MB 로 축소 (시작이 1~2초 느려짐)
    $publishArgs += @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
                      '-p:EnableCompressionInSingleFile=true')
} else {
    # 폴더형: 실행 시 임시폴더 압축 해제가 없어 백신 휴리스틱 오탐이 가장 적음
    $publishArgs += @('-p:PublishSingleFile=false')
}

Write-Host "빌드 중: $Mode / $rid ..." -ForegroundColor Cyan
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { Write-Host '[오류] 빌드 실패' -ForegroundColor Red; exit 1 }

# 배포용 zip 생성
$zip = "$outDir.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zip
Write-Host "완료: $outDir" -ForegroundColor Green
Write-Host "압축: $zip"   -ForegroundColor Green

# 선택: USB 로 바로 복사
if ($CopyTo -ne '') {
    $dest = Join-Path ($CopyTo.TrimEnd('\') + '\') 'UsbBackup'
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -Path (Join-Path $outDir '*') -Destination $dest -Recurse -Force
    Write-Host "USB 복사 완료: $dest" -ForegroundColor Green
}
