param([Parameter(Mandatory=$true)][string]$TestExecutable)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$testDirectory=Join-Path ([IO.Path]::GetTempPath()) ('CodexMsixVerification-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testDirectory | Out-Null
$package=Join-Path $testDirectory "Codex publisher's package.msix"
$verifier=Join-Path $testDirectory 'verify.ps1'
$installer=Join-Path $testDirectory 'install.ps1'
$fixtureTrust=[PSCustomObject]@{Status='Valid';Subject='CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B';NullCertificate=$false}
$deployment=[PSCustomObject]@{Count=0;Version='26.1.8.0';Result='success'}
$fixtureProcesses=@()
function Get-Process {param($Name,$ErrorAction) return $fixtureProcesses}
# Only the OS trust result is injected. The generated production verifier checks
# real fixture bytes, hashes, ZIP manifests and the exact signer identity.
function Get-AuthenticodeSignature {
    param($LiteralPath)
    $certificate=if($fixtureTrust.NullCertificate){$null}else{
        [PSCustomObject]@{Subject=$fixtureTrust.Subject;Issuer='CN=Microsoft Marketplace CA G 026, O=Microsoft Corporation'}
    }
    [PSCustomObject]@{Status=$fixtureTrust.Status;StatusMessage='Fixture trust result';SignerCertificate=$certificate}
}
function New-Package {
    param([string]$Name='OpenAI.Codex',[string]$Publisher='CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B',[string]$Version='26.1.9.0',[string]$Architecture='x64')
    if(Test-Path -LiteralPath $package){Remove-Item -LiteralPath $package}
    $archive=[IO.Compression.ZipFile]::Open($package,[IO.Compression.ZipArchiveMode]::Create)
    try {
        $entry=$archive.CreateEntry('AppxManifest.xml')
        $writer=New-Object IO.StreamWriter($entry.Open())
        try {$writer.Write("<Package><Identity Name='$Name' Publisher='$Publisher' Version='$Version' ProcessorArchitecture='$Architecture'/></Package>")}finally{$writer.Dispose()}
    }finally{$archive.Dispose()}
    $null=& $TestExecutable '--write-verifier' $verifier $package '26.1.9.0' 'x64'
    if($LASTEXITCODE -ne 0){throw 'Cannot generate MSIX verifier'}
}
function Expect-Rejection {
    param([string]$Expected,[string]$Name)
    $rejected=$false
    try { & $verifier | Out-Null } catch {
        if($_.Exception.Message -notlike "*$Expected*"){throw}
        $rejected=$true
    }
    if(-not $rejected){throw "Expected rejection: $Name"}
    Write-Host "PASS $Name"
}
function Get-AppxPackage {
    param($Name)
    if($Name -ne 'OpenAI.Codex'){throw 'Unexpected package query'}
    if($deployment.Result -in @('missing','first')){return}
    [PSCustomObject]@{Version=[version]$deployment.Version;Status='Ok';PackageFamilyName='OpenAI.Codex_2p2nqsd0c76g0';PackageFullName="OpenAI.Codex_$($deployment.Version)_x64__2p2nqsd0c76g0"}
}
function Add-AppxPackage {
    param($LiteralPath,[switch]$ForceTargetApplicationShutdown,[switch]$ForceApplicationShutdown)
    if($LiteralPath -ne $package){throw 'Unexpected installer path'}
    if($ForceApplicationShutdown -or $args.Count){throw 'Unexpected deployment options'}
    if($ForceTargetApplicationShutdown.IsPresent -ne ($deployment.Result -eq 'confirmed')){throw 'Expected target-only shutdown exclusively on confirmed retry'}
    $deployment.Count++
    if($deployment.Result -eq 'first'){$deployment.Result='success'}
    if($deployment.Result -eq 'busy'){throw 'Deployment failed with HRESULT: 0x80073D02, resources in use'}
    if($deployment.Result -in @('success','confirmed')){$deployment.Version='26.1.9.0'}
}
try {
    New-Package
    $output=& $verifier
    if($output -notmatch 'MSIX verified'){throw 'Valid Codex Store publisher was rejected'}
    Write-Host 'PASS valid_store_signature_without_microsoft_in_subject'
    foreach($status in @('NotSigned','HashMismatch','NotTrusted','UnknownError')){
        $fixtureTrust.Status=$status
        Expect-Rejection "status=$status" "reject_signature_$status"
    }
    $fixtureTrust.Status='Valid'
    $fixtureTrust.Subject='CN=Microsoft Corporation'
    Expect-Rejection 'signer publisher mismatch' 'reject_other_microsoft_signer'
    $fixtureTrust.Subject='CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B'
    $fixtureTrust.NullCertificate=$true
    Expect-Rejection 'signer publisher mismatch' 'reject_missing_signer'
    $fixtureTrust.NullCertificate=$false
    New-Package -Name 'Other.App'; Expect-Rejection 'identity mismatch' 'reject_other_package'
    New-Package -Publisher 'CN=Other'; Expect-Rejection 'identity mismatch' 'reject_manifest_publisher'
    New-Package -Version '26.1.8.0'; Expect-Rejection 'identity mismatch' 'reject_wrong_version'
    New-Package -Architecture 'arm64'; Expect-Rejection 'identity mismatch' 'reject_wrong_architecture'
    New-Package
    $bytes=[IO.File]::ReadAllBytes($package);$bytes[0]=$bytes[0] -bxor 1;[IO.File]::WriteAllBytes($package,$bytes)
    Expect-Rejection 'SHA-256 mismatch' 'reject_changed_cached_bytes'
    [IO.File]::WriteAllBytes($package,[byte[]]@(1,2,3))
    Expect-Rejection 'size mismatch' 'reject_changed_cached_size'
    New-Package
    $null=& $TestExecutable '--write-installer' $installer $package '26.1.9.0' 'x64'
    if($LASTEXITCODE -ne 0){throw 'Cannot generate MSIX installer'}
    $output=& $installer
    if($deployment.Count -ne 1 -or -not ($output -match 'MSIX_DEPLOY_REGISTERED')){throw 'Registration was not confirmed'}
    Write-Host 'PASS installed_target_registration_confirmed'
    $deployment.Version='26.1.8.0'
    $deployment.Result='not-registered'
    try {
        & $installer | Out-Null
        throw 'Expected missing registration to fail'
    } catch {
        if($_.Exception.Message -notlike '*not registered a healthy target package*'){throw}
    }
    Write-Host 'PASS success_exit_without_registration_rejected'
    $deployment.Version='26.1.10.0'
    $output=& $installer
    if($deployment.Count -ne 2 -or -not ($output -match 'already current or newer')){throw 'Newer package should not deploy'}
    Write-Host 'PASS concurrent_newer_registration_skips_deployment'
    $deployment.Version='26.1.8.0'
    $deployment.Result='busy'
    try {
        & $installer | Out-Null
        throw 'Expected in-use deployment to fail'
    } catch {
        if($_.Exception.Message -notlike 'MSIX_IN_USE:*0x80073D02*'){throw}
    }
    if($deployment.Count -ne 3){throw 'Unexpected retry without confirmation'}
    Write-Host 'PASS in_use_identified_without_automatic_shutdown'
    $deployment.Result='confirmed'
    $null=& $TestExecutable '--write-confirmed-installer' $installer $package '26.1.9.0' 'x64'
    if($LASTEXITCODE -ne 0){throw 'Cannot generate confirmed MSIX installer'}
    $output=& $installer
    if($deployment.Count -ne 4 -or -not ($output -match 'MSIX_DEPLOY_REGISTERED')){throw 'Confirmed update was not registered'}
    Write-Host 'PASS confirmed_retry_closes_target_package_only'
    $deployment.Version='26.1.8.0'
    $deployment.Result='success'
    $null=& $TestExecutable '--write-system-updater' $installer $package '26.1.9.0' 'x64'
    if($LASTEXITCODE -ne 0){throw 'Cannot generate in-place system updater'}
    $tokens=$null;$errors=$null
    [System.Management.Automation.Language.Parser]::ParseFile($installer,[ref]$tokens,[ref]$errors) | Out-Null
    if($errors.Count){throw 'System update script syntax error'}
    $output=& $installer
    if($deployment.Count -ne 5 -or -not ($output -match 'MSIX_DEPLOY_REGISTERED')){throw 'System in-place update not verified'}
    Write-Host 'PASS system_update_deploys_without_force_and_checks_registration'
    $deployment.Result='missing'
    try {
        & $installer | Out-Null
        throw 'Expected missing system installation to stop update'
    } catch {
        if($_.Exception.Message -notlike '*System installation disappeared*'){throw}
    }
    if($deployment.Count -ne 5){throw 'Missing system installation caused deployment'}
    Write-Host 'PASS system_removed_between_checks_does_not_reinstall'
    $null=& $TestExecutable '--write-first-installer' $installer $package '26.1.9.0' 'x64'
    if($LASTEXITCODE -ne 0){throw 'Cannot generate first system installer'}
    $deployment.Result='first'
    $output=& $installer
    if($deployment.Count -ne 6 -or -not ($output -match 'MSIX_DEPLOY_REGISTERED')){throw 'First system installation not verified'}
    Write-Host 'PASS first_system_install_registers_verified_msix'
    try {& $installer | Out-Null;throw 'Expected race rejection'} catch {
        if($_.Exception.Message -notlike '*System installation appeared*'){throw}
    }
    if($deployment.Count -ne 6){throw 'Concurrent install was overwritten'}
    Write-Host 'PASS first_install_rechecks_absence_before_deployment'
    $deployment.Result='first';$fixtureProcesses=@([PSCustomObject]@{Id=123})
    try {& $installer | Out-Null;throw 'Expected running rejection'} catch {
        if($_.Exception.Message -notlike '*Codex is running*'){throw}
    }
    if($deployment.Count -ne 6){throw 'First install ignored running app'}
    Write-Host 'PASS first_install_does_not_install_over_running_portable'
}finally{
    # Explicitly scoped disposable fixtures only; no real app is installed or closed.
    Remove-Item -LiteralPath $testDirectory -Recurse -Force
}
