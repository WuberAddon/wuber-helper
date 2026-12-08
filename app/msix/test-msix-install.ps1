$ErrorActionPreference = "Stop"

$msixRoot = $PSScriptRoot
$runId = [Guid]::NewGuid().ToString("N")
$outDir = Join-Path $env:TEMP "wuber-msix-test-out-$runId"
$fakeGame = Join-Path $env:TEMP "wuber-fake-wow-$runId"
$cert = $null
$cerPath = $null
$installedPkg = $null
$signedMsix = $null
$trustedThumbprint = $null

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$devMode = (Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock" -ErrorAction SilentlyContinue).AllowDevelopmentWithoutDevLicense -eq 1

try {
    & (Join-Path $msixRoot "build-msix.ps1") -OutDir $outDir
    $msixFile = Get-ChildItem -LiteralPath $outDir -Filter "*.msix" | Select-Object -First 1
    if ($null -eq $msixFile) {
        throw "No .msix file produced in $outDir"
    }

    if ($isAdmin) {
        $signedMsix = Join-Path $outDir ($msixFile.BaseName + "-signed.msix")
        Copy-Item -LiteralPath $msixFile.FullName -Destination $signedMsix -Force

        $signTool = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending |
            Select-Object -First 1 -ExpandProperty FullName
        if ([string]::IsNullOrWhiteSpace($signTool)) {
            throw "signtool.exe not found under Windows Kits 10."
        }

        $cert = New-SelfSignedCertificate `
            -Type Custom `
            -Subject "CN=A61F6DEB-3EBD-4BA3-9A4A-D492B002AD84" `
            -KeyUsage DigitalSignature `
            -FriendlyName "WuberHelper Throwaway Test Cert" `
            -CertStoreLocation "Cert:\CurrentUser\My" `
            -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")

        & $signTool sign /fd SHA256 /sha1 $cert.Thumbprint $signedMsix
        if ($LASTEXITCODE -ne 0) {
            throw "signtool.exe failed with exit code $LASTEXITCODE"
        }

        $cerPath = Join-Path $outDir "throwaway-test.cer"
        Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
        Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\LocalMachine\TrustedPeople" | Out-Null
        $trustedThumbprint = $cert.Thumbprint

        Add-AppxPackage -Path $signedMsix
    } elseif ($devMode) {
        $devStage = Join-Path $env:TEMP ("wuber-msix-dev-stage-" + $runId)
        $devAssets = Join-Path $devStage "Assets"
        New-Item -ItemType Directory -Force -Path $devAssets | Out-Null
        $devPub = Join-Path $env:TEMP ("wuber-msix-dev-pub-" + $runId)
        dotnet publish (Join-Path (Split-Path -Parent $msixRoot) "WuberHelper\WuberHelper.csproj") `
            -c Release -r win-x64 --self-contained `
            -p:PublishSingleFile=true `
            -p:EnableCompressionInSingleFile=true `
            -o $devPub
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed with exit code $LASTEXITCODE"
        }
        Copy-Item -LiteralPath (Join-Path $devPub "WuberHelper.exe") -Destination (Join-Path $devStage "WuberHelper.exe") -Force
        Copy-Item -Path (Join-Path $msixRoot "Assets\*.png") -Destination $devAssets -Force
        Copy-Item -LiteralPath (Join-Path $msixRoot "AppxManifest.xml") -Destination (Join-Path $devStage "AppxManifest.xml") -Force
        Add-AppxPackage -Register (Join-Path $devStage "AppxManifest.xml")
    } else {
        throw "Cannot install unsigned or self-signed MSIX: Windows Developer Mode is off and this shell is not Administrator."
    }

    $installedPkg = Get-AppxPackage -Name "Wuber.WuberHelper" | Select-Object -First 1
    if ($null -eq $installedPkg) {
        throw "Wuber.WuberHelper did not appear in Get-AppxPackage after Add-AppxPackage."
    }

    $foreverDir = Join-Path $fakeGame "_forever_"
    $wuberAddonDir = Join-Path $foreverDir "Interface\AddOns\Wuber"
    $savedVarsDir = Join-Path $foreverDir "WTF\Account\TESTACC\SavedVariables"
    New-Item -ItemType Directory -Force -Path $wuberAddonDir | Out-Null
    New-Item -ItemType Directory -Force -Path $savedVarsDir | Out-Null

    Set-Content -LiteralPath (Join-Path $wuberAddonDir "Wuber.toc") -Value "## Interface: 16001`n## Version: 2.6.1" -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $savedVarsDir "Wuber.lua") -Value "WuberDB = {}" -Encoding UTF8

    $aliasExe = Join-Path $env:LOCALAPPDATA "Microsoft\WindowsApps\WuberHelper.exe"
    if (-not (Test-Path -LiteralPath $aliasExe)) {
        throw "App execution alias not found at $aliasExe"
    }

    $output = & $aliasExe --self-check-folder $fakeGame 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        throw "Packaged WuberHelper.exe --self-check-folder failed ($LASTEXITCODE): $output"
    }

    $dataLua = Join-Path $foreverDir "Interface\AddOns\WuberHelper\Data.lua"
    if (-not (Test-Path -LiteralPath $dataLua)) {
        throw "Data.lua was NOT created at real path: $dataLua"
    }

    $content = Get-Content -LiteralPath $dataLua -Raw
    if ($content -notmatch "WuberHelperData") {
        throw "Data.lua at $dataLua did not contain WuberHelperData."
    }

    Write-Output "PASS: Packaged MSIX installed, ran via execution alias, and wrote Data.lua to real path $dataLua"
    Write-Output $output.Trim()
}
finally {
    if ($null -ne $installedPkg) {
        Remove-AppxPackage -Package $installedPkg.PackageFullName -ErrorAction SilentlyContinue
    }
    if (-not [string]::IsNullOrWhiteSpace($trustedThumbprint)) {
        Remove-Item -LiteralPath ("Cert:\LocalMachine\TrustedPeople\" + $trustedThumbprint) -ErrorAction SilentlyContinue
    }
    if ($null -ne $cert) {
        Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $cert.Thumbprint) -ErrorAction SilentlyContinue
    }
    if ($null -ne $cerPath -and (Test-Path -LiteralPath $cerPath)) {
        Remove-Item -LiteralPath $cerPath -Force -ErrorAction SilentlyContinue
    }
    if ($null -ne $signedMsix -and (Test-Path -LiteralPath $signedMsix)) {
        Remove-Item -LiteralPath $signedMsix -Force -ErrorAction SilentlyContinue
    }
}
