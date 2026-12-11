#Requires -Version 7.0
# fuaran-program — "drop into the repo, run one command, the thing works".
# Stage-0 shape (library-only): tool restore -> format -> pins -> build -> test [-> pack].
[CmdletBinding()]
param(
    [switch] $SkipFormat,
    [switch] $SkipBuild,
    [switch] $SkipTests,
    # Skip the Fable parity leg (needs node + the Fable tool). The .NET legs
    # still run — a partial gate is honest; a silently-skipped one is not.
    [switch] $SkipFable,
    # Skip the pin preflight. It reaches the package registry; an unreachable
    # one is already reported as unverified rather than failed, so this is for
    # deliberately working against an unpublished local pack, not for going
    # offline.
    [switch] $SkipPins,
    # Pack the shipping packages into the shared local feed for downstream
    # consumption. Off by default: packing is an inner-loop publication step,
    # not part of the verify gate.
    [switch] $Pack,
    # Phase 1985 - the gate LANE. A lane SELECTS which checks run after the build; it never
    # drops tool restore, format, the pin preflight or the build, and `-Skip*` switches compose
    # with it unchanged.
    #
    #   full - every Expecto runner and the Fable parity leg: exactly the gate as it stood before
    #          lanes existed. The default, so `pwsh ./run.ps1` is unchanged, and the only lane a
    #          release or a recorded gate run may cite.
    #   fast - every Expecto runner; the Fable parity leg is skipped, by name. The pre-merge lane.
    #   pure - only the runners named in $pureRunners below: suites that read neither the
    #          filesystem nor the conformance corpus. Runs without the corpus present. Since
    #          fuaran#2012 that list is EMPTY (see it below), so this lane is restore, format,
    #          pins and build, and every runner is reported skipped by name.
    #
    # The split is chosen from a measurement, not a guess (2026-10-02, warm tree, full lane):
    # tool restore 1.0s, format 6.2s, pins 4.5s, build 104.7s; the runners, each wall-clock
    # including `dotnet run`'s per-project up-to-date check - Bench 23.9s, Bounded.Tests 24.0s,
    # Parity.Tests 29.7s, Runtime.Tests 26.1s, Server.Tests 28.9s, Tests 20.9s (all but the last
    # left with the UI adapters in fuaran#2012, as did the UI family's half of the Fable leg); the Fable parity
    # leg 258.1s (compile 247.8s, node 10.3s). Every runner's own test execution is 1-6s and the
    # rest of its wall-clock is the up-to-date check every runner pays alike, so no test project
    # is slow - including the two that host the proof oracle's differential - and dropping one
    # would buy ~25s at the price of a conformance or parity leg. The Fable leg is about half of
    # the whole gate, and it is the one thing `fast` drops.
    [ValidateSet('pure', 'fast', 'full')]
    [string] $Lane = 'full',
    # fuaran#2011 - the conformance corpus's SCENARIO FAMILIES this run certifies, by name
    # (the manifest's `scenarioFamilies`). Omitted, every declared family runs - the gate as
    # it stood. `-Families driver-semantics-toy` runs the toy witness's family alone: every
    # suite that reads a family consults the selection and SKIPS a deselected one by name,
    # and a name the manifest does not declare fails the run rather than matching nothing.
    # Passed to the suites as FUARAN_PROGRAM_FAMILIES, which a caller may also set directly.
    # Which suites certify which family, and the one suite that reads its family on every run
    # regardless, is recorded by a test (tests/Fuaran.Program.Tests/ToyFamilyTests.fs).
    [string[]] $Families
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# Seeded deliberately. `$LASTEXITCODE` is $null in a fresh session until a NATIVE
# command runs, and every stage below guards on `-ne 0` — so with a stage skipped
# the first such guard compared $null, took the branch, and `exit $null` returned
# 0. `-SkipFormat` therefore ran the pin preflight and then exited GREEN, having
# built nothing and tested nothing. A gate that reports success for work it did
# not do is the failure this file's other comments exist to rule out.
# The `global:` scope is load-bearing: a plain assignment creates a SCRIPT-scope copy,
# and when this file is invoked with `&` that copy shadows the real exit code, so
# every guard below reads 0 whatever the native command returned.
$global:LASTEXITCODE = 0

# The runners the `pure` lane admits. Named rather than inferred: whether a suite touches the
# filesystem or the corpus is a property of its code, not of its name or its project file. A name
# here that matches no runner is REFUSED below rather than ignored, so a rename cannot quietly
# empty the lane.
#
# EMPTY since fuaran#2012. The two runners it named then (Fuaran.Program.Bounded.Tests and
# Fuaran.Program.Runtime.Tests) were UI-typed suites and left with the UI adapters for the UI tier's
# repository. Fuaran.Program.Tests reads the filesystem and the corpus, and the Fuaran.Program.Bounded.Tests
# here now is a NEW suite of that name (fuaran#2878) that reads the sources under src/, so neither is pure.
# An empty list is a DECLARED state rather than a renamed one: the lane builds and runs nothing,
# and says so below, instead of reporting a green it did not earn.
$pureRunners = @()

function Write-Skip([string] $what, [string] $why) {
    Write-Host "── $($what): SKIPPED — $why ──" -ForegroundColor Yellow
}

if ($Lane -ne 'full') {
    Write-Host "── lane '$Lane' (the citable gate is the full lane: pwsh ./run.ps1) ──" -ForegroundColor Yellow
}

if ($Families) {
    $env:FUARAN_PROGRAM_FAMILIES = ($Families -join ',')
}
if ($env:FUARAN_PROGRAM_FAMILIES) {
    Write-Host "── scenario families selected: $($env:FUARAN_PROGRAM_FAMILIES) ──" -ForegroundColor Yellow
}

function Start-CapturedProcess([string] $fileName, [string[]] $arguments, [string] $outPath, [string] $errPath) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $fileName
    foreach ($arg in $arguments) {
        [void]$psi.ArgumentList.Add($arg)
    }
    $psi.WorkingDirectory = $PSScriptRoot
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true

    $proc = [System.Diagnostics.Process]::new()
    $proc.StartInfo = $psi
    [void]$proc.Start()

    $outStream = [System.IO.File]::Create($outPath)
    $errStream = [System.IO.File]::Create($errPath)
    $stdoutTask = $proc.StandardOutput.BaseStream.CopyToAsync($outStream)
    $stderrTask = $proc.StandardError.BaseStream.CopyToAsync($errStream)

    [pscustomobject]@{
        Process    = $proc
        StdoutTask = $stdoutTask
        StderrTask = $stderrTask
        OutStream  = $outStream
        ErrStream  = $errStream
        OutPath    = $outPath
        ErrPath    = $errPath
    }
}

function Wait-CapturedProcess($handle) {
    try {
        $handle.Process.WaitForExit()
        [System.Threading.Tasks.Task]::WaitAll(@($handle.StdoutTask, $handle.StderrTask))
        return $handle.Process.ExitCode
    }
    finally {
        $handle.OutStream.Dispose()
        $handle.ErrStream.Dispose()
        $handle.Process.Dispose()
    }
}

function Write-CapturedOutput($handle) {
    if (Test-Path $handle.OutPath) {
        Get-Content -Path $handle.OutPath | ForEach-Object { Write-Host $_ }
    }
    if ((Test-Path $handle.ErrPath) -and (Get-Item $handle.ErrPath).Length -gt 0) {
        Get-Content -Path $handle.ErrPath | ForEach-Object { Write-Host $_ }
    }
}

function Sync-InRepoAssemblies([System.IO.DirectoryInfo[]] $projects) {
    # Phase 3042 (D96): a solution build refreshes each library's own bin/ output
    # but MSBuild incremental builds do not always re-copy transitively-referenced
    # assemblies into every test runner's bin/. Before invoking test runners directly
    # without a per-project MSBuild pass, verify SHA-256 byte identity for every
    # in-repo library present in each runner's bin/Debug/net10.0/ and refresh any
    # stale copy (dll + pdb). This eliminates the transitive-copy hazard in ~10 ms.
    $libOutputs = @{}
    $libRoots = @(
        Get-ChildItem -Path src -Directory -ErrorAction SilentlyContinue
        Get-Item -Path 'proofs/oracle' -ErrorAction SilentlyContinue
    )
    foreach ($dir in $libRoots) {
        $fsproj = Get-ChildItem -Path $dir.FullName -Filter *.fsproj -File | Select-Object -First 1
        if (-not $fsproj) { continue }
        $asmName = $fsproj.BaseName
        $dll = Join-Path $dir.FullName "bin/Debug/net10.0/$asmName.dll"
        if (Test-Path $dll) {
            $libOutputs["$asmName.dll"] = @{
                Dll  = $dll
                Pdb  = Join-Path $dir.FullName "bin/Debug/net10.0/$asmName.pdb"
                Hash = (Get-FileHash -Path $dll -Algorithm SHA256).Hash
            }
        }
    }

    foreach ($project in $projects) {
        $binDir = Join-Path $project.FullName 'bin/Debug/net10.0'
        if (-not (Test-Path $binDir)) { continue }
        foreach ($dllName in $libOutputs.Keys) {
            $targetDll = Join-Path $binDir $dllName
            if (-not (Test-Path $targetDll)) { continue }
            $src = $libOutputs[$dllName]
            $targetHash = (Get-FileHash -Path $targetDll -Algorithm SHA256).Hash
            if ($targetHash -ne $src.Hash) {
                Copy-Item -Path $src.Dll -Destination $targetDll -Force
                if (Test-Path $src.Pdb) {
                    $targetPdb = [System.IO.Path]::ChangeExtension($targetDll, '.pdb')
                    Copy-Item -Path $src.Pdb -Destination $targetPdb -Force
                }
            }
        }
    }
}

$tempLogs = [System.Collections.Generic.List[string]]::new()
$newTempLog = {
    $p = Join-Path ([System.IO.Path]::GetTempPath()) ("fuaran-program-gate-" + [guid]::NewGuid().ToString('N') + '.log')
    [void]$tempLogs.Add($p)
    $p
}

try {
    # Phase 3042 (D96): overlap the read-only pin preflight with tool restore + Fantomas
    # when both stages run, then print pin output in its original position before the build.
    $pinsHandle = $null
    $pinsScript = Join-Path $PSScriptRoot 'tools/check-pins.ps1'
    if (-not $SkipPins -and -not $SkipFormat) {
        $pinsHandle = Start-CapturedProcess 'pwsh' @('-NoProfile', '-File', $pinsScript) (& $newTempLog) (& $newTempLog)
    }

    if (-not $SkipFormat) {
        dotnet tool restore
        if ($LASTEXITCODE -ne 0) {
            if ($pinsHandle) { [void](Wait-CapturedProcess $pinsHandle) }
            exit $LASTEXITCODE
        }
        dotnet fantomas src tests
        if ($LASTEXITCODE -ne 0) {
            if ($pinsHandle) { [void](Wait-CapturedProcess $pinsHandle) }
            exit $LASTEXITCODE
        }
    }
    else { Write-Skip 'tool restore + format' '-SkipFormat' }

    # Re-seeded before every stage, not only once: a stage that runs no native command
    # would otherwise read whatever the previous stage left behind.
    $global:LASTEXITCODE = 0
    if (-not $SkipPins) {
        # BEFORE the build, deliberately. A pin naming a version no source serves is
        # not an error to NuGet — it is NU1603, a warning, after which the nearest
        # higher version is substituted and the build proceeds against a package
        # nobody chose. Downstream that float has already presented as four
        # assembly-reference errors in the Fable leg, naming its cause nowhere. Run
        # first, so the one-line diagnosis arrives before the misdirection does.
        if ($pinsHandle) {
            $pinsExit = Wait-CapturedProcess $pinsHandle
            Write-CapturedOutput $pinsHandle
            $pinsHandle = $null
            if ($pinsExit -ne 0) { exit $pinsExit }
        }
        else {
            & $pinsScript
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }
    }
    else { Write-Skip 'pin preflight' '-SkipPins' }

    $global:LASTEXITCODE = 0
    if (-not $SkipBuild) {
        dotnet build Fuaran.Program.slnx --nologo
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    else { Write-Skip 'build' '-SkipBuild' }

    # Collect every post-build leg (Expecto/bench runners + Fable parity) and run them in
    # parallel, then emit each leg's full output verbatim in deterministic original order.
    $legs = [System.Collections.Generic.List[object]]::new()

    $global:LASTEXITCODE = 0
    if (-not $SkipTests) {
        $testProjects =
            Get-ChildItem -Path tests -Directory |
                Where-Object { Get-ChildItem -Path $_.FullName -Filter *.fsproj -File } |
                Where-Object { (Get-Content (Get-ChildItem -Path $_.FullName -Filter *.fsproj -File)[0].FullName -Raw) -match '<OutputType>Exe</OutputType>' } |
                Sort-Object Name
        if ($Lane -eq 'pure' -and $pureRunners.Count -eq 0) {
            Write-Host "── lane 'pure' admits no runner since fuaran#2012: built and formatted, NO TESTS RUN ──" -ForegroundColor Yellow
        }
        if ($Lane -eq 'pure') {
            $unknown = @($pureRunners | Where-Object { $_ -notin @($testProjects | ForEach-Object Name) })
            if ($unknown.Count -gt 0) {
                # A stale name would shrink the lane silently; a lane must never get quietly weaker.
                Write-Error "-Lane pure names runner(s) that do not exist under tests/: $($unknown -join ', ')." -ErrorAction Continue
                $global:LASTEXITCODE = 1
                exit 1
            }
        }

        $selectedProjects = [System.Collections.Generic.List[System.IO.DirectoryInfo]]::new()
        foreach ($project in $testProjects) {
            if ($Lane -eq 'pure' -and $project.Name -notin $pureRunners) {
                Write-Skip "tests: $($project.Name)" "not in lane 'pure'"
                continue
            }
            [void]$selectedProjects.Add($project)
        }

        if (-not $SkipBuild -and $selectedProjects.Count -gt 0) {
            Sync-InRepoAssemblies $selectedProjects.ToArray()
        }

        foreach ($project in $selectedProjects) {
            $fsproj = (Get-ChildItem -Path $project.FullName -Filter *.fsproj -File)[0]
            $dllPath = Join-Path $project.FullName "bin/Debug/net10.0/$($fsproj.BaseName).dll"
            $outPath = & $newTempLog
            $errPath = & $newTempLog
            if (-not $SkipBuild -and (Test-Path $dllPath)) {
                $handle = Start-CapturedProcess 'dotnet' @($dllPath) $outPath $errPath
            }
            else {
                $handle = Start-CapturedProcess 'dotnet' @('run', '--project', $project.FullName) $outPath $errPath
            }
            [void]$legs.Add([pscustomobject]@{
                Header = "── tests: $($project.Name) ──"
                Handle = $handle
            })
        }
    }
    else { Write-Skip 'tests' '-SkipTests' }

    $global:LASTEXITCODE = 0
    if ($SkipTests -or $SkipFable) {
        Write-Skip 'parity leg (Fable)' $(if ($SkipTests) { '-SkipTests' } else { '-SkipFable' })
    }
    elseif ($Lane -ne 'full') {
        # The one stage a lane drops: about half the gate's wall-clock (see the -Lane comment).
        Write-Skip 'parity leg (Fable)' "lane '$Lane' (the full lane runs it)"
    }
    else {
        # Leg (c) of the tier-parity family: the SAME runner compiled to JavaScript,
        # reading the SAME scenario files — the conformance corpus's driver-semantics-toy
        # family (the UI-vocabulary family's leg left with the UI adapters in
        # fuaran#2012, and runs in the UI tier's repository). "It compiles under Fable" and "it behaves the same under Fable" are
        # different claims and only the second one matters, which is why this is a run
        # and not just a compile.
        #
        # --noCache is load-bearing: a cached Fable compile can serve a pass for
        # sources that no longer exist, which is the false-clean this leg exists to
        # rule out.
        #
        # The corpus is a sibling clone and a BUILD INPUT, resolved the same way the
        # .NET legs resolve it: FUARAN_PROGRAM_SPEC, else the sibling path. Its
        # absence fails this leg rather than skipping it.
        if (-not (Get-Command node -CommandType Application -ErrorAction SilentlyContinue)) {
            Write-Host "── parity leg (Fable): SKIPPED — node not found on PATH ──" -ForegroundColor Yellow
        }
        else {
            $spec =
                if ($env:FUARAN_PROGRAM_SPEC) { $env:FUARAN_PROGRAM_SPEC }
                else { Join-Path $PSScriptRoot '../Fuaran-UI/fuaran-program-spec' }
            $corpus = Join-Path $spec 'wire-fixtures'
            if (-not (Test-Path (Join-Path $corpus 'manifest.json'))) {
                throw "The conformance corpus is not present at '$corpus'. It is a sibling clone and a BUILD INPUT to this gate — clone it beside this repository, or point FUARAN_PROGRAM_SPEC at it."
            }

            $resolvedCorpus = (Resolve-Path $corpus).Path
            $fableCmd = "dotnet fable tests/Fuaran.Program.Parity.Fable/FableParity.fsproj -o tests/Fuaran.Program.Parity.Fable/output --noCache; if (`$LASTEXITCODE -ne 0) { exit `$LASTEXITCODE }; node tests/Fuaran.Program.Parity.Fable/output/Main.js '$($resolvedCorpus.Replace("'", "''"))'; exit `$LASTEXITCODE"
            $fableOut = & $newTempLog
            $fableErr = & $newTempLog
            $fableHandle = Start-CapturedProcess 'pwsh' @('-NoProfile', '-Command', $fableCmd) $fableOut $fableErr
            [void]$legs.Add([pscustomobject]@{
                Header = '── parity leg (Fable/node) ──'
                Handle = $fableHandle
            })
        }
    }

    $firstFailure = 0
    foreach ($leg in $legs) {
        $legExit = Wait-CapturedProcess $leg.Handle
        Write-Host $leg.Header
        Write-CapturedOutput $leg.Handle
        if ($legExit -ne 0 -and $firstFailure -eq 0) {
            $firstFailure = $legExit
        }
    }
    if ($firstFailure -ne 0) {
        $global:LASTEXITCODE = $firstFailure
        exit $firstFailure
    }
}
finally {
    foreach ($p in $tempLogs) {
        if (Test-Path $p) {
            Remove-Item -Path $p -Force -ErrorAction SilentlyContinue
        }
    }
}

if ($Pack) {
    # The shared local folder feed, resolved relative to this repo — the same
    # path nuget.config declares as `local`, so a fresh pack shadows a released
    # package at the same version for inner-loop iteration.
    $feed = Join-Path $PSScriptRoot '../../local-nuget-feed'
    if (-not (Test-Path $feed)) {
        throw "Local folder feed not found at '$feed'. Packing is for developing this tier alongside a consumer that restores from it; create the folder, or drop -Pack."
    }

    $packable =
        Get-ChildItem -Path src -Recurse -Filter *.fsproj |
            Where-Object { (Get-Content $_.FullName -Raw) -match '<IsPackable>true</IsPackable>' } |
            Sort-Object Name
    foreach ($project in $packable) {
        Write-Host "── pack: $($project.BaseName) ──"
        dotnet pack $project.FullName -c Release -o $feed --nologo
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}
