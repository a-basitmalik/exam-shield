[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallDirectory = "$env:ProgramFiles\ExamShield\DeviceAgent",
    [switch]$RemoveBinaries,
    [switch]$RemoveData,
    [string]$DataRoot = "$env:ProgramData\ExamShield"
)

$ErrorActionPreference = 'Stop'
$serviceName = 'ExamShieldDeviceAgent'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this uninstaller from an elevated administrator PowerShell session.'
}
if ($env:OS -ne 'Windows_NT') { throw 'The Device Agent can only be uninstalled on Windows.' }

if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, 'Stop and remove the local ExamShield Device Agent service')) {
    $service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($service) {
        if ($service.Status -ne 'Stopped') {
            Stop-Service -Name $serviceName -Force
            $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
        }
        & sc.exe delete $serviceName | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Windows service deletion failed.' }
    }
    if ($RemoveBinaries -and (Test-Path $InstallDirectory)) { Remove-Item -Path $InstallDirectory -Recurse -Force }
    if ($RemoveData -and (Test-Path $DataRoot)) {
        Write-Warning 'Removing the data root deletes local audit and backup evidence. Confirm this is retained elsewhere.'
        Remove-Item -Path $DataRoot -Recurse -Force
    } else {
        Write-Host "Audit, diagnostics and backup data retained at $DataRoot"
    }
    Write-Host 'No Windows lockdown policy was changed by service uninstall.'
}
