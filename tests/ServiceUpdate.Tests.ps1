$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\shared\windows-service-update.ps1')
$testRoot=Join-Path ([IO.Path]::GetTempPath()) ('CodexServiceTest-'+[Guid]::NewGuid().ToString('N'))
$packageRoot=Join-Path $testRoot 'OpenAI.Codex_fixture'
$exe=Join-Path $packageRoot 'app\resources\codex-windows-sandbox-service.exe'
New-Item -ItemType Directory -Path (Split-Path $exe) -Force | Out-Null
[IO.File]::WriteAllText($exe,'fixture, never executed')
$manifest=Join-Path $packageRoot 'AppxManifest.xml'
$validManifest='<Package xmlns:d="urn:desktop6"><Identity Name="OpenAI.Codex" Publisher="CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B" Version="26.1.8.0"/><Applications><Application><Extensions><d:Extension Category="windows.service" Executable="app/resources/codex-windows-sandbox-service.exe"><d:Service Name="CodexSandboxService.OpenAI.Codex"/></d:Extension></Extensions></Application></Applications></Package>'
[IO.File]::WriteAllText($manifest,$validManifest)
$state=@{}
function Reset-Fixture {
    $state.Clear()
    $state.Version='26.1.8.0';$state.Path='"'+$exe+'"';$state.Stops=0;$state.Starts=0;$state.Deploys=0
    $state.FailStop=$false;$state.FailStart=$false;$state.Respawn=$false;$state.Scans=0
    $state.Service=[PSCustomObject]@{Status='Running';Name='CodexSandboxService.OpenAI.Codex';DependentServices=@()}
    $state.Service | Add-Member ScriptMethod WaitForStatus {param($desired,$timeout) if([string]$this.Status -ne [string]$desired){throw 'Fixture timeout'}}
    [IO.File]::WriteAllText($manifest,$validManifest)
}
function Get-CodexWindowsAppsRoot {return $testRoot}
function Get-AppxPackage {param($Name) if($Name -ne 'OpenAI.Codex'){throw 'Wrong package query'};[PSCustomObject]@{PackageFamilyName='OpenAI.Codex_2p2nqsd0c76g0';Publisher='CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B';Version=$state.Version;InstallLocation=$packageRoot;Status='Ok'}}
function Get-CimInstance {param($ClassName,$Filter,$ErrorAction) if($Filter -cne "Name='CodexSandboxService.OpenAI.Codex'"){throw 'Wrong service query'};[PSCustomObject]@{PathName=$state.Path;StartName='LocalSystem'}}
function Get-Service {param($Name,$ErrorAction) if($Name -cne 'CodexSandboxService.OpenAI.Codex'){throw 'Wrong service target'};return $state.Service}
function Get-Process {param($Name,$ErrorAction) $state.Scans++; if($state.Respawn -and $state.Scans -gt 1){[PSCustomObject]@{Path=(Join-Path $packageRoot 'app\Codex.exe')}}}
function Invoke-CimMethod {
    param($Query,$MethodName,$ErrorAction)
    if($args.Count -or $Query -cne "SELECT * FROM Win32_Service WHERE Name='CodexSandboxService.OpenAI.Codex'"){throw 'Unsafe service operation'}
    if($MethodName -eq 'StopService'){$state.Stops++;$state.Service.Status='Stopped';if($state.FailStop){throw 'Stop denied after transition'}}
    elseif($MethodName -eq 'StartService'){$state.Starts++;if($state.FailStart){throw 'Start denied'};$state.Service.Status='Running'}
    else {throw 'Unexpected service operation'}
    [PSCustomObject]@{ReturnValue=0}
}
function Check($condition,$name){if(!$condition){throw "FAIL $name"};Write-Host "PASS $name"}
function Reject($action,$message) {
    $caught=$false
    try{& $action | Out-Null}catch{if($_.Exception.Message -notlike "*$message*"){throw};$caught=$true}
    if(!$caught){throw "Expected failure: $message"}
}
try {
    Reset-Fixture
    Invoke-CodexServiceUpdate {$state.Deploys++} | Out-Null
    Check ($state.Stops -eq 1 -and $state.Starts -eq 1 -and $state.Deploys -eq 1 -and $state.Service.Status -eq 'Running') 'service_success_restores_running_state'
    Reset-Fixture
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++;throw 'Install failed'}} 'Install failed'
    Check ($state.Starts -eq 1 -and $state.Service.Status -eq 'Running') 'service_restored_after_deployment_failure'
    Reset-Fixture
    $state.Service.Status='Stopped'
    Invoke-CodexServiceUpdate {$state.Deploys++} | Out-Null
    Check ($state.Stops -eq 0 -and $state.Starts -eq 0 -and $state.Deploys -eq 1) 'initially_stopped_service_is_not_started'
    Reset-Fixture
    $state.Path='"C:\foreign\codex-windows-sandbox-service.exe"'
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++}} 'does not belong'
    Check ($state.Stops -eq 0 -and $state.Starts -eq 0 -and $state.Deploys -eq 0) 'foreign_service_path_refused'
    Reset-Fixture
    $state.Path+=' --unexpected'
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++}} 'does not belong'
    Check ($state.Stops -eq 0) 'unrecognized_service_arguments_refused'
    Reset-Fixture
    [IO.File]::WriteAllText($manifest,$validManifest.Replace('CodexSandboxService.OpenAI.Codex','Other.Service'))
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++}} 'Unexpected packaged service'
    Check ($state.Stops -eq 0) 'foreign_manifest_service_refused'
    Reset-Fixture
    [IO.File]::WriteAllText($manifest,$validManifest.Replace('app/resources/codex-windows-sandbox-service.exe','../outside.exe'))
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++}} 'escapes verified package'
    Check ($state.Stops -eq 0) 'manifest_path_traversal_refused'
    Reset-Fixture
    $state.Service.DependentServices=@([PSCustomObject]@{Status='Running'})
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++}} 'depend on Codex'
    Check ($state.Stops -eq 0 -and $state.Deploys -eq 0) 'dependent_services_are_never_stopped'
    Reset-Fixture
    $state.FailStop=$true
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++}} 'Stop denied'
    Check ($state.Starts -eq 1 -and $state.Deploys -eq 0) 'stop_failure_attempts_restore_without_install'
    Reset-Fixture
    $state.FailStart=$true
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++}} '服务恢复失败'
    Check ($state.Starts -eq 1) 'restore_failure_is_reported_not_success'
    Reset-Fixture
    $state.Respawn=$true
    Reject {Invoke-CodexServiceUpdate {$state.Deploys++}} 'Codex restarted'
    Check ($state.Deploys -eq 0 -and $state.Starts -eq 1) 'respawn_cancels_install_and_restores_service'
    Reset-Fixture
    Reject {Invoke-CodexServiceUpdate {$state.Path='C:\foreign.exe'}} '服务恢复失败'
    Check ($state.Starts -eq 0) 'changed_service_identity_is_not_started'
    Reset-Fixture
    Invoke-CodexServiceUpdate {
        $state.Version='26.1.9.0'
        [IO.File]::WriteAllText($manifest,$validManifest.Replace('26.1.8.0','26.1.9.0'))
    } | Out-Null
    Check ($state.Starts -eq 1) 'updated_package_manifest_is_revalidated_for_restore'
    $tokens=$null;$parseErrors=$null
    [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '..\shared\windows-service-update.ps1'),[ref]$tokens,[ref]$parseErrors) | Out-Null
    Check ($parseErrors.Count -eq 0) 'embedded_service_script_valid_powershell'
} finally {
    $resolved=[IO.Path]::GetFullPath($testRoot)
    if($resolved.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase) -and (Split-Path $resolved -Leaf) -like 'CodexServiceTest-*') {Remove-Item -LiteralPath $resolved -Recurse -Force}
}
