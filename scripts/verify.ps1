# Runs scripts/verify.sh (the CI gates G1-G6 on this machine) through Git Bash, so there is one implementation.
# Usage: scripts\verify.ps1 [--no-frontend]
$bash = Join-Path (Split-Path (Split-Path (Get-Command git).Source)) 'bin\bash.exe'
if (-not (Test-Path $bash)) { throw "Git Bash not found next to git ($bash). Install Git for Windows." }
# .NET on Windows ignores TZ, so the TZ=Europe/Sarajevo of verify.sh does not reach the tests here. The time tests need a
# zone outside UTC (R-051, R-109, Q-175) and fail on a UTC machine, so stop first with the reason (test owner, 2026-12-21).
if ([TimeZoneInfo]::Local.BaseUtcOffset -eq [TimeSpan]::Zero) {
  throw "This machine's time zone ($([TimeZoneInfo]::Local.Id)) has no offset from UTC, and the time tests need one (Q-175). Set a zone such as 'Central European Standard Time' (Set-TimeZone), or run scripts/verify.sh, which sets TZ=Europe/Sarajevo."
}
& $bash (Join-Path $PSScriptRoot 'verify.sh') @args
exit $LASTEXITCODE
