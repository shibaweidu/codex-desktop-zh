[CmdletBinding()]
param([string]$LiveManifest)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root 'obj\workspace-tests'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$compilerArgs = @('/nologo','/target:exe','/platform:x64','/codepage:65001','/nowarn:0649',"/out:$out\WorkspaceTests.exe",'/main:CodexZhLauncher.WorkspaceTests')
foreach($name in @('System.dll','System.Core.dll','System.Net.Http.dll','System.Web.Extensions.dll','System.Xml.dll','System.Xml.Linq.dll','System.IO.Compression.dll')) {
    $compilerArgs += "/reference:$(Join-Path $framework $name)"
}
$compilerArgs += "/resource:$root\shared\theme-script.js,CodexZhLauncher.Shared.theme-script.js"
$compilerArgs += "/resource:$root\shared\windows-service-update.ps1,CodexZhLauncher.Shared.windows-service-update.ps1"
$compilerArgs += (Join-Path $root 'src\CodexServiceUpdate.cs')
$compilerArgs += (Join-Path $root 'src\CodexProcessProbe.cs')
$compilerArgs += (Join-Path $root 'src\CodexDiscovery.cs'), (Join-Path $root 'src\ProcessRunner.cs')
$compilerArgs += (Join-Path $root 'src\CodexInstallPolicy.cs')
$compilerArgs += (Join-Path $root 'src\CodexImport.cs'), (Join-Path $root 'src\CodexConfigFile.cs'), (Join-Path $root 'tests\CodexImportTests.cs')
foreach($file in @('src\CodexDownloads.cs','src\CodexPortableManager.cs','src\CodexPortableShortcut.cs','src\AppActivation.cs','src\WorkspaceSettings.cs','src\AppLog.cs','src\Models.cs','src\CodexProcessManager.cs','tests\PortableTests.cs','tests\WorkspaceTests.cs','tests\DownloadResumeTests.cs')) { $compilerArgs += (Join-Path $root $file) }
& (Join-Path $framework 'csc.exe') $compilerArgs
if($LASTEXITCODE -ne 0) { throw 'Workspace test compilation failed.' }
$scriptPath=Join-Path $out 'CodexInstallScript.ps1'
$env:CODEX_ZH_TEST_SCRIPT=$scriptPath
if($LiveManifest) { & "$out\WorkspaceTests.exe" $LiveManifest }
else { & "$out\WorkspaceTests.exe" }
if($LASTEXITCODE -ne 0) { throw 'Workspace tests failed.' }
$tokens=$null;$parseErrors=$null
[System.Management.Automation.Language.Parser]::ParseFile($scriptPath,[ref]$tokens,[ref]$parseErrors) | Out-Null
if($parseErrors.Count -gt 0) { throw ('Generated AppX install script has syntax errors: '+(($parseErrors | ForEach-Object { $_.Message }) -join '; ')) }
Write-Host 'PASS generated_windows_install_script_powershell_syntax'
& (Join-Path $root 'tests\MsixVerification.Tests.ps1') -TestExecutable "$out\WorkspaceTests.exe"
& (Join-Path $root 'tests\ServiceUpdate.Tests.ps1')
Remove-Item Env:\CODEX_ZH_TEST_SCRIPT -ErrorAction SilentlyContinue
