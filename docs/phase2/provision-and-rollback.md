# Provisioning and rollback runbook

This runbook is for one explicitly authorized Windows Enterprise/Education VM or lab PC. Do not use a student’s personal machine or a production lab. Keep a VM snapshot or equivalent out-of-band backup and a second local administrator account whose login has been witnessed before apply.

## 1. Publish without changing policy

From an administrator workstation with .NET 10:

```powershell
dotnet publish src/ExamShield.DeviceAgent/ExamShield.DeviceAgent.csproj -c Release -r win-x64 --self-contained false -o .\artifacts\agent
dotnet publish src/ExamShield.Student.Wpf/ExamShield.Student.Wpf.csproj -c Release -r win-x64 --self-contained false -o .\artifacts\student
dotnet publish src/ExamShield.Provisioning/ExamShield.Provisioning.csproj -c Release -r win-x64 --self-contained false -o .\artifacts\provisioning
```

Code-sign the three executables using the institution’s approved signing process. Record SHA-256 values. Phase 2 intentionally contains no signing key or bypass.

## 2. Prerequisites and authorization

1. Confirm Windows SKU/build is supported and install the official Shell Launcher and Keyboard Filter optional features through normal IT image management.
2. Create `ExamShieldStudent` as a standard local account. It must not be an administrator.
3. Create/test an independent rescue administrator. Record its SID and a non-secret evidence reference proving a witnessed login.
4. Take a VM snapshot or equivalent backup and record its reference.
5. Set `EXAMSHIELD_DEVICE_ID` to the approved device identifier and create the signed/approved enrollment manifest at `%ProgramData%\ExamShield\enrollment.json`.
6. Confirm a single monitor, local console, free disk, endpoint protection, time service, and signed WPF path.

## 3. Install the read-only Device Agent

In an elevated PowerShell session:

```powershell
.\scripts\windows\install-device-agent.ps1 `
  -PublishDirectory .\artifacts\agent `
  -DeviceId LAB-PILOT-01 `
  -ExamAccountSid 'S-1-5-21-…' `
  -ExamAccountName ExamShieldStudent `
  -StudentAppPath 'C:\Program Files\ExamShield\Student\ExamShield.Student.Wpf.exe'
```

The service runs as LocalService and receives only a local ACL-scoped named pipe. Installation does not configure Shell Launcher, Keyboard Filter, AppLocker, firewall, accounts, restart, or sign-out.

Clean service removal:

```powershell
.\scripts\windows\uninstall-device-agent.ps1 -RemoveBinaries
```

Audit/backups are retained unless `-RemoveData` is separately requested.

## 4. Inspect and preview (read-only)

```powershell
$tool = '.\artifacts\provisioning\ExamShield.Provisioning.exe'
& $tool inspect --device-id LAB-PILOT-01 --account ExamShieldStudent --app 'C:\Program Files\ExamShield\Student\ExamShield.Student.Wpf.exe'

& $tool preview `
  --device-id LAB-PILOT-01 --account ExamShieldStudent `
  --app 'C:\Program Files\ExamShield\Student\ExamShield.Student.Wpf.exe' `
  --institution-owned --it-approval IT-CHANGE-1234 `
  --rescue-sid 'S-1-5-21-…' --rescue-login-evidence WITNESS-2026-11-01-A `
  --snapshot-ref VM-SNAPSHOT-2026-11-01-A --operator 'IT Operator Name' `
  --profile strict --output C:\Temp\examshield-preview.json
```

Stop if any blocker exists. The tool refuses unsupported SKU, unenrolled device, admin exam account, absent rescue admin, unsigned/untrusted WPF binary, existing AppLocker rules requiring a merge, absent Keyboard Filter breakout, unavailable WMI, or missing application path.

## 5. Explicit apply

Review the JSON preview with a second IT operator. Then, from an elevated administrator session only:

```powershell
& $tool apply-to-test-account --preview C:\Temp\examshield-preview.json --confirm 'CONFIRM MANAGED TEST DEVICE'
```

Order is safety-critical:

1. re-inspect identity and elevation;
2. capture all adapter state;
3. write and hash the backup manifest;
4. configure Shell Launcher for the exact exam SID with exit action `0` (restart shell);
5. configure the discovered Keyboard Filter predefined keys, preserve breakout, and exclude administrators;
6. apply AppLocker collections in `AuditOnly` mode only; and
7. read settings back.

The tool never forces a reboot/sign-out. It returns those requirements. A successful apply is **not** a verified restricted session.

## 6. Verify after sign-in

Sign out and enter the exact exam account locally. Run:

```powershell
& $tool verify --account ExamShieldStudent --profile strict
```

Complete `manual-tests.json` only from observed results and include evidence references. Do not mark a key, launch, crash, rescue, display, accessibility, or rollback test verified without performing it. The web provider may be switched to local native mode with `EXAMSHIELD_PILOT_PROVIDER=native`.

## 7. Rollback from the independent admin session

Do not rely on the student WPF app. Log in as the rescue administrator and use the exact manifest printed during apply:

```powershell
& $tool rollback --manifest 'C:\ProgramData\ExamShield\backups\backup-….json' --confirm 'ROLLBACK MANAGED TEST DEVICE'
```

Rollback reverses adapters in reverse order, restores the previous local AppLocker XML, predefined Keyboard Filter/settings and Shell Launcher account state, then reads each back. If any read-back mismatches, the result remains failed/recovery-required.

After tool read-back, an independent operator must still:

1. restart/sign in as required;
2. confirm the rescue administrator has normal Explorer;
3. confirm the former exam account has its previous shell;
4. confirm ordinary approved applications launch;
5. verify Keyboard Filter is at its prior state;
6. retain audit and incident logs; and
7. record the snapshot/rollback evidence hashes.

If rollback or rescue login fails, stop the pilot, isolate the VM/device, restore the out-of-band snapshot, preserve evidence, and do not proceed to another device.
