[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory = $true)][ValidateScript({ Test-Path $_ -PathType Container })][string]$PublishDirectory,
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9._-]{3,80}$')][string]$DeviceId,
    [Parameter(Mandatory = $true)][ValidatePattern('^S-1-5-21-[0-9-]+$')][string]$ExamAccountSid,
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9._-]{1,64}$')][string]$ExamAccountName,
    [Parameter(Mandatory = $true)][ValidateScript({ Test-Path $_ -PathType Leaf })][string]$StudentAppPath,
    [string]$InstallDirectory = "$env:ProgramFiles\ExamShield\DeviceAgent",
    [string]$DataRoot = "$env:ProgramData\ExamShield"
)

$ErrorActionPreference = 'Stop'
$serviceName = 'ExamShieldDeviceAgent'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this installer from an elevated administrator PowerShell session.'
}
if ($env:OS -ne 'Windows_NT') { throw 'The Device Agent can only be installed on Windows.' }

$sourceExe = Join-Path (Resolve-Path $PublishDirectory) 'ExamShield.DeviceAgent.exe'
if (-not (Test-Path $sourceExe -PathType Leaf)) { throw "Published agent executable not found: $sourceExe" }
$resolvedStudentApp = (Resolve-Path $StudentAppPath).Path

if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, 'Install/update local ExamShield Device Agent service only')) {
    $existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($existing -and $existing.Status -ne 'Stopped') {
        Stop-Service -Name $serviceName -Force
        $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
    }

    New-Item -ItemType Directory -Path $InstallDirectory -Force | Out-Null
    New-Item -ItemType Directory -Path $DataRoot -Force | Out-Null
    Copy-Item -Path (Join-Path (Resolve-Path $PublishDirectory) '*') -Destination $InstallDirectory -Recurse -Force

    # LocalService owns service data; administrators recover it; the restricted account can only read client artifacts.
    & icacls.exe $DataRoot /inheritance:r /grant:r '*S-1-5-19:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "*$ExamAccountSid`:(OI)(CI)RX" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Failed to set the protected data-directory ACL.' }

    $binary = Join-Path $InstallDirectory 'ExamShield.DeviceAgent.exe'
    if (-not $existing) {
        & sc.exe create $serviceName "binPath= `"$binary`"" 'start= auto' 'obj= NT AUTHORITY\LocalService' 'DisplayName= ExamShield Device Agent' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Windows service creation failed.' }
    } else {
        & sc.exe config $serviceName "binPath= `"$binary`"" 'start= auto' 'obj= NT AUTHORITY\LocalService' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Windows service update failed.' }
    }

    $serviceKey = "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName"
    $serviceEnvironment = @(
        "EXAMSHIELD_DEVICE_ID=$DeviceId",
        "EXAMSHIELD_AGENT_CLIENT_SIDS=$ExamAccountSid",
        "EXAMSHIELD_EXAM_ACCOUNT=$ExamAccountName",
        "EXAMSHIELD_EXAM_ACCOUNT_SID=$ExamAccountSid",
        "EXAMSHIELD_STUDENT_APP=$resolvedStudentApp",
        "EXAMSHIELD_DATA_ROOT=$DataRoot"
    )
    New-ItemProperty -Path $serviceKey -Name Environment -PropertyType MultiString -Value $serviceEnvironment -Force | Out-Null
    Start-Service -Name $serviceName
    (Get-Service -Name $serviceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(20))

    $hash = (Get-FileHash -Path $binary -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "Installed $serviceName as LocalService. Agent SHA-256: $hash"
    Write-Host 'No Shell Launcher, Keyboard Filter, AppLocker, firewall, account, restart, or sign-out setting was changed.'
}
