param(
    [string]$Version = "",
    [string]$PublishDir = "",
    [string]$OutDir = "",
    [switch]$MakeUpload
)

$ErrorActionPreference = "Stop"

$msixRoot = $PSScriptRoot
$appRoot = Split-Path -Parent $msixRoot
$csprojPath = Join-Path $appRoot "WuberHelper\WuberHelper.csproj"

if ([string]::IsNullOrWhiteSpace($Version)) {
    $xml = [xml](Get-Content -LiteralPath $csprojPath)
    $Version = ($xml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).Trim()
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Could not determine version from $csprojPath"
}

$parts = $Version.Split('.')
if ($parts.Length -eq 3) {
    $msixVersion = "$Version.0"
} elseif ($parts.Length -eq 4) {
    $msixVersion = $Version
} else {
    throw "Unsupported version format '$Version'. Expected Major.Minor.Patch or Major.Minor.Patch.Revision."
}

if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $PublishDir = Join-Path $env:TEMP ("wuber-helper-pub-" + [Guid]::NewGuid().ToString("N"))
    dotnet publish (Join-Path $appRoot "WuberHelper\WuberHelper.csproj") `
        -c Release -r win-x64 --self-contained `
        -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=true `
        -p:Version=$Version `
        -o $PublishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }
}

$exePath = Join-Path $PublishDir "WuberHelper.exe"
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Missing published executable at $exePath"
}

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $appRoot "msix\out"
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$makeAppx = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if ([string]::IsNullOrWhiteSpace($makeAppx)) {
    throw "makeappx.exe not found under Windows Kits 10."
}

$stageDir = Join-Path $env:TEMP ("wuber-helper-msix-stage-" + [Guid]::NewGuid().ToString("N"))
$stageAssets = Join-Path $stageDir "Assets"
New-Item -ItemType Directory -Force -Path $stageAssets | Out-Null

Copy-Item -LiteralPath $exePath -Destination (Join-Path $stageDir "WuberHelper.exe") -Force
Copy-Item -Path (Join-Path $msixRoot "Assets\*.png") -Destination $stageAssets -Force

$manifestXml = [xml](Get-Content -LiteralPath (Join-Path $msixRoot "AppxManifest.xml"))
$manifestXml.Package.Identity.SetAttribute("Version", $msixVersion)
$manifestOut = Join-Path $stageDir "AppxManifest.xml"
$manifestXml.Save($manifestOut)

$msixName = "WuberHelper-$Version-x64.msix"
$msixPath = Join-Path $OutDir $msixName
if (Test-Path -LiteralPath $msixPath) {
    Remove-Item -LiteralPath $msixPath -Force
}

& $makeAppx pack /o /d $stageDir /p $msixPath
if ($LASTEXITCODE -ne 0) {
    throw "makeappx.exe failed with exit code $LASTEXITCODE"
}

if ($MakeUpload) {
    $uploadPath = Join-Path $OutDir "WuberHelper-$Version-x64.msixupload"
    $uploadZip = "$uploadPath.zip"
    if (Test-Path -LiteralPath $uploadPath) {
        Remove-Item -LiteralPath $uploadPath -Force
    }
    if (Test-Path -LiteralPath $uploadZip) {
        Remove-Item -LiteralPath $uploadZip -Force
    }
    Compress-Archive -LiteralPath $msixPath -DestinationPath $uploadZip -Force
    Move-Item -LiteralPath $uploadZip -Destination $uploadPath -Force
    Write-Output "Created $uploadPath"
}

Write-Output "Created $msixPath"
