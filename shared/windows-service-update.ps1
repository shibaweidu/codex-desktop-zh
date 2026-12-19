# Embedded in the launcher; never loaded from a writable script during elevation.
Add-Type -AssemblyName System.ServiceProcess
function Get-CodexSystemPackage {
    $p=Get-AppxPackage -Name 'OpenAI.Codex' | Where-Object { $_.PackageFamilyName -eq 'OpenAI.Codex_2p2nqsd0c76g0' } | Sort-Object Version -Descending | Select-Object -First 1
    if(!$p -or $p.Publisher -cne 'CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B' -or $p.Status -ne 'Ok'){throw 'Cannot verify installed Codex package'}
    return $p
}
function Get-CodexWindowsAppsRoot { Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'WindowsApps' }
function Assert-CodexSafePath([string]$Path,[string]$Root) {
    $full=[IO.Path]::GetFullPath($Path)
    $prefix=[IO.Path]::GetFullPath($Root).TrimEnd('\')+'\'
    if(!$full.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){throw 'Service path escapes verified package'}
    $item=Get-Item -LiteralPath $full -Force -ErrorAction Stop
    while($item) {
        if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Reparse point in service path'}
        $item=if($item -is [IO.DirectoryInfo]){$item.Parent}else{$item.Directory}
    }
    return $full
}
function Get-CodexVerifiedService {
    $p=Get-CodexSystemPackage
    $root=Assert-CodexSafePath $p.InstallLocation (Get-CodexWindowsAppsRoot)
    $manifest=Assert-CodexSafePath (Join-Path $root 'AppxManifest.xml') $root
    $settings=New-Object Xml.XmlReaderSettings
    $settings.DtdProcessing=[Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver=$null
    $reader=[Xml.XmlReader]::Create($manifest,$settings)
    try { $xml=New-Object Xml.XmlDocument; $xml.XmlResolver=$null; $xml.Load($reader) } finally { $reader.Dispose() }
    $identity=$xml.SelectSingleNode('/*[local-name()="Package"]/*[local-name()="Identity"]')
    if($identity.Name -cne 'OpenAI.Codex' -or $identity.Publisher -cne $p.Publisher -or [version]$identity.Version -ne [version]$p.Version){throw 'Installed manifest identity mismatch'}
    $extensions=@($xml.SelectNodes('//*[local-name()="Extension" and @Category="windows.service"]'))
    if($extensions.Count -ne 1){throw 'Unsupported Codex service declaration'}
    $services=@($extensions[0].SelectNodes('./*[local-name()="Service"]'))
    $name='CodexSandboxService.OpenAI.Codex'
    if($services.Count -ne 1 -or $services[0].Name -cne $name){throw 'Unexpected packaged service name'}
    $relative=[string]$extensions[0].Executable
    if([IO.Path]::IsPathRooted($relative) -or [string]::IsNullOrWhiteSpace($relative)){throw 'Invalid packaged service executable'}
    $exe=Assert-CodexSafePath (Join-Path $root $relative) $root
    if([IO.Path]::GetFileName($exe) -ine 'codex-windows-sandbox-service.exe'){throw 'Unexpected service executable'}
    $configs=@(Get-CimInstance Win32_Service -Filter "Name='CodexSandboxService.OpenAI.Codex'" -ErrorAction Stop)
    if($configs.Count -ne 1){throw 'Cannot identify Codex service'}
    $config=$configs[0]
    # Refuse arguments, another account, or an executable from another package.
    $binary=([string]$config.PathName).Trim()
    if($binary.StartsWith('"') -and $binary.EndsWith('"')){$binary=$binary.Substring(1,$binary.Length-2)}
    if($binary -ine $exe -or $config.StartName -ine 'LocalSystem'){throw 'Service configuration does not belong to verified Codex package'}
    return Get-Service -Name $name -ErrorAction Stop
}
function Assert-CodexNotRunning {
    $p=Get-CodexSystemPackage
    $prefix=([IO.Path]::GetFullPath($p.InstallLocation)).TrimEnd('\')+'\'
    foreach($process in @(Get-Process -Name Codex,ChatGPT -ErrorAction SilentlyContinue)) {
        try {$path=$process.Path} catch {throw 'Cannot verify running Codex process'}
        if(!$path -or $path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){throw 'Codex restarted; close the target application before updating'}
    }
}
function Invoke-CodexServiceUpdate([scriptblock]$Deploy) {
    Assert-CodexNotRunning
    $service=Get-CodexVerifiedService
    if($service.Status -notin @('Running','Stopped')){throw 'Codex service is transitioning; retry later'}
    $restore=$false
    $failure=$null
    try {
        if($service.Status -eq 'Running') {
            if(@($service.DependentServices | Where-Object {$_.Status -ne 'Stopped'}).Count){throw 'Other services depend on Codex; refusing cascading stop'}
            $service=Get-CodexVerifiedService
            $restore=$true
            Write-Output '正在停止已核验的 Codex 沙箱服务…'
            # WMI StopService returns immediately, does not cascade to dependents,
            # and lets WaitForStatus enforce the deadline (Stop-Service may wait).
            $stopped=Invoke-CimMethod -Query "SELECT * FROM Win32_Service WHERE Name='CodexSandboxService.OpenAI.Codex'" -MethodName StopService -ErrorAction Stop
            if($stopped.ReturnValue -ne 0){throw ('Cannot stop Codex service: '+$stopped.ReturnValue)}
            $service.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped,[TimeSpan]::FromSeconds(20))
        }
        $service=Get-CodexVerifiedService
        if($service.Status -ne 'Stopped'){throw 'Codex service restarted; update cancelled'}
        Assert-CodexNotRunning
        Write-Output 'Codex 沙箱服务已停止，开始安装已验证的更新…'
        & $Deploy
    } catch { $failure=$_.Exception.Message }
    finally {
        if($restore) {
            try {
                Write-Output '正在检查并恢复 Codex 沙箱服务…'
                $service=Get-CodexVerifiedService
                if($service.Status -eq 'StopPending'){$service.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped,[TimeSpan]::FromSeconds(20))}
                $service=Get-CodexVerifiedService
                if($service.Status -eq 'Stopped'){
                    $started=Invoke-CimMethod -Query "SELECT * FROM Win32_Service WHERE Name='CodexSandboxService.OpenAI.Codex'" -MethodName StartService -ErrorAction Stop
                    if($started.ReturnValue -ne 0){throw ('Cannot start Codex service: '+$started.ReturnValue)}
                }
                $service.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Running,[TimeSpan]::FromSeconds(20))
                Write-Output 'Codex 沙箱服务已恢复运行。'
            } catch { $failure=([string]$failure+' 服务恢复失败：'+$_.Exception.Message) }
        }
    }
    if($failure){throw $failure}
}
