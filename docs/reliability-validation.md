# Reliability and contract fix validation

Validated on 2026-12-13, Windows x64, local NTFS, .NET SDK 10.0.405 and runtime
10.0.16. Baseline commit: `c3493a2`. Changes remain on local branch
`codex/reliability-contract-fixes`; nothing was published, pushed, or merged.

## Behavior and regression coverage

- F1: every operation reloads the actual JSON under the complete existing file lock;
  snapshot metadata and timestamp manipulation are removed. Tests cover equal-length
  external edits with restored timestamps, reads, and unrelated subsequent mutations.
- F2: corruption backups have timestamp plus unique ID and use non-overwriting moves.
  Two recoveries at identical fixed time retain both originals. The original backup
  naming assertion was updated for the intentional new naming contract.
- F3: undefined priorities, negative versions, blank titles, and inconsistent completion
  state trigger the existing backup-and-reset policy with field/task diagnostics.
  Legacy missing userId/version/updatedAtUtc and valid empty lists still load. Two old
  fixtures now use `Complete` to construct valid completion timestamps; their original
  assertions remain intact. Duplicate-ID and batch atomicity tests remain enabled.
- F4: optional create/update due dates are string-or-null date-time schemas. Required
  firstDueAtUtc remains a string and null is rejected. Schema and real HTTP tests agree.
- F5: controlled-time HTTP tests over both repositories verify repeated completion
  preserves version, audit time, and completion time. Normal PUT still saves/increments.
- F6: enabled non-positive permit/window settings fail startup with configuration keys
  in the error. Disabled invalid values still start and serve requests; valid limiter
  behavior retains its existing tests.
- F7: only Windows sharing/lock violation HRESULTs and Linux EAGAIN/EWOULDBLOCK are
  retried. Classification tests cover unrelated I/O errors; real lock tests cover
  contention, timeout, cancellation while waiting, and a non-contention open failure.
- Actual temporary-write and destination-replacement failures preserve the old bytes
  and observable state in existing and fresh repositories; replacement tests also check
  the completed temporary file to establish that failure occurred at replacement.
- A test-only console helper, without new package dependencies, runs in actual child
  processes. Bounded stdin/stdout coordination covers shared additions, stale update
  rejection, and release of an OS-held lock after process termination.

## Commands and results

Baseline `dotnet test UAI.ZeroVP.sln --configuration Release --no-restore`:
391 passed, 2 opt-in performance tests skipped (393 total).
New deterministic F1/F2 tests were run before the fixes: all 3 failed as expected,
then all 3 passed after the fixes.

Final required validation:

```powershell
dotnet restore UAI.ZeroVP.sln
dotnet build UAI.ZeroVP.sln --configuration Release --no-restore
dotnet format UAI.ZeroVP.sln --verify-no-changes --no-restore
dotnet test UAI.ZeroVP.sln --configuration Release --no-build
git diff --check
```

Restore, build, whole-solution formatting verification, and diff check passed.
Final build: 0 warnings, 0 errors. Final tests: 423 passed, 2 skipped, 0 failed
(425 total; 32 additional cases). Windows child-process tests passed.

Performance commands (same existing tests and unchanged 500 ms p99 threshold):

```powershell
$env:RUN_PERFORMANCE_TESTS = "true"
try {
    dotnet test UAI.ZeroVP.sln --configuration Release --filter "Category=Performance" --logger "console;verbosity=detailed"
} finally {
    Remove-Item Env:RUN_PERFORMANCE_TESTS
}
```

Modified checkout: 1 passed (reads), 1 failed (writes). Write p99 values were
531.06 ms POST, 592.56 ms PUT, 545.80 ms complete, and 588.00 ms DELETE.
An isolated temporary `git archive HEAD` baseline export was then tested with the
same command/environment: 2 passed. Baseline write p99 values were 250.72, 219.36,
211.86, and 177.31 ms respectively. These are single runs, roughly 2.1-3.3x write
regression, not statistical proof. See [all endpoint results](api-performance.md).
The performance failure is unresolved; no threshold or existing assertion was relaxed.

## Platform and guarantee limits

Docker is not installed. Ubuntu WSL was checked: local ext4, unprivileged user,
but `dotnet` is not installed. NixOS WSL also has no `dotnet` on PATH. Linux/Docker
process and failure tests were therefore not executed; their runtime behavior remains
unverified here. Permission-based Linux failure tests require an unprivileged user.

The supported model is cooperating processes on a single host with local file locking
and atomic same-directory rename. External editors must use the same lock or stop all
instances, and advance versions when editing records if stale clients should conflict.
Synchronous filesystem I/O cannot be forcibly cancelled. Health is a repository read,
not proof of write access, free disk space, limiter operation, or durability.
A successful save makes a complete replacement visible to subsequent cooperating
readers. No power-loss/host-crash durability claim follows from these tests. Corruption
still backs up and resets; temporary-file cleanup after a failed save was left unchanged.
