[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateScript({ Test-Path $_ -PathType Leaf })][string]$ProvisioningExecutable,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$ProvisioningArguments
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Provisioning is Windows-only.' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Use an elevated administrator PowerShell session for apply, verify and rollback. Inspect/preview may run directly without this wrapper.'
}
& (Resolve-Path $ProvisioningExecutable).Path @ProvisioningArguments
exit $LASTEXITCODE
