$ErrorActionPreference = 'Stop'
$sdk = Join-Path $env:LOCALAPPDATA 'CydStatsDev\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $sdk)) { $sdk = 'dotnet' }
Push-Location $PSScriptRoot
try {
    & $sdk test CydStats.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    & $sdk publish CpuService/CpuService.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish
    if ($LASTEXITCODE -ne 0) { throw 'CPU service publish failed.' }
    & $sdk publish CydStats/CydStats.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    $exe = Join-Path $PSScriptRoot 'publish/CydStats.exe'
    $process = Start-Process -FilePath $exe -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Self-test failed with code $($process.ExitCode)" }
    Get-Item -LiteralPath $exe | Select-Object FullName, Length
}
finally {
    Pop-Location
}
