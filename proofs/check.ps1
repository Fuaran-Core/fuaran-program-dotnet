#Requires -Version 7.0
<#
.SYNOPSIS
    The whole proof leg for every model under proofs/ — Phase 1715's
    bounded-fold theorem, Phase 1716's budget theorem, Phase 1717's
    staging theorem, Phase 1759's effect-gate theorem and Phase 1977's
    undo theorem.

.DESCRIPTION
    Self-contained and runnable from the repository root:

        pwsh ./proofs/check.ps1

    Seven steps, in this order, each refusing rather than warning. Steps
    2-4 and 6 run once PER MODULE in `$modules` below; step 5 builds the
    one oracle project every extraction compiles into; step 7 builds the
    release asset the models ship to other repositories in.

      1. Resolve the pinned F* release named in `fstar-pin.json` — an
         existing $env:FSTAR_HOME first, then a previous download under
         `proofs/.fstar/`, then a fresh download whose SHA-256 must match
         the pin.
      2. CHECK each module on it, with `--report_assumes error` so an
         `assume` or an `admit` fails the leg rather than quietly
         weakening a theorem.
      3. EXTRACT each to F# from the checked cache.
      4. BYTE-DIFF each extraction against its committed `oracle/*.fs`.
         This is the step that makes the committed file trustworthy:
         the repository builds and tests against a copy, and this says
         the copy is what the prover produced.
      5. BUILD the oracle project, so a committed extraction that no
         longer compiles is caught here rather than in someone else's
         gate.
      6. RUN each module's differential hosts — Expecto lists inside
         the test projects the module names, each running the extracted
         model beside production and requiring them to agree. Since
         fuaran#2017 every module's FIRST host is in
         `Fuaran.Program.Tests`, at the toy witness, in a project that
         reaches no UI type: that is the host its claims name. Since
         fuaran#2012 it is the ONLY host: the UI adapters left the
         repository, and the second hosts at the UI witness went with them
         (the two claims about the adapter's own code are hosted beside it
         now, over BoundedFold.fst, Budget.fst and their extractions as
         that repository pins them, in the release asset of step 7 — see
         proofs.json `repo`). Skippable with
         `-SkipHost`, because it needs the solution built and the proof
         half does not — and the toy-family hosts need the conformance
         corpus (`FUARAN_PROGRAM_SPEC` or the sibling clone), exactly as
         `run.ps1` does.
      7. BUILD the release asset, `proofs-program-<version>.tar`
         (Phase 2383, DECISIONS.md D67), from `asset.json`'s declared
         list with the proof kit's builder — the kit asset pinned in
         `proofs-kit.json`, verified by sha256 before it is unpacked —
         and hold its sha256 to the one `asset.json` commits. The
         asset is how a repository whose leg re-checks these models
         takes them: pinned by sha256, opened read-only, never copied.
         `-AssetOnly` runs this step alone, with no prover; it is what
         the `Proofs.Asset` test family and the publish workflow run.

    Two things about reproducibility are worth knowing before reading
    the flags.

    **Proof hints no longer exist.** `--record_hints` and `--use_hints`
    were removed from F*, so the usual way of pinning a proof's SMT
    search is unavailable. What replaces it is the PIN (this is why
    `fstar-pin.json` records the release, its hash, and the bundled Z3
    version), a MARGIN on `--z3rlimit` well above what any query here
    needs, and `--quake`, which re-runs every query under different
    seeds and fails unless it succeeds every time. `-Runs N` repeats the
    whole check N times from a COLD cache with `--quake 3` on, which is
    what the CI job does: a proof that passes once may be riding a
    lucky seed, and three cold runs of three seeds is cheap evidence
    that it is not.

    **The toolchain is a large download and is NOT a build dependency.**
    Nothing in `run.ps1`, `dotnet build`, or the ordinary CI matrix
    needs it — the extractions are committed precisely so a contributor
    with no interest in proofs never installs a prover. This script is
    the only thing that does.

    **Adding a module** is one entry in `$modules`: its source, its
    committed extraction, and its differential hosts — for each, the
    test project and Expecto list, and the case-count floor that list
    declares.
    Nothing else in this file names a module.

.PARAMETER Runs
    Repeat the check that many times from a cold cache, with
    `--quake 3`. Default 1. The CI job runs 3.

.PARAMETER SkipHost
    Skip step 6 (the differential hosts). The proofs, the extractions,
    the byte-diffs and the oracle build still run.

.PARAMETER FStarHome
    An F* installation to use instead of resolving the pin. Overrides
    $env:FSTAR_HOME. The version is REPORTED and, when it differs from
    the pin, called out loudly — a green run against an unpinned prover
    is a different claim from a green run against the pinned one.

.PARAMETER AssetOnly
    Run step 7 alone — build the release asset and hold its sha256 to
    `asset.json` — and exit: 0 when it matches, 1 when a declared file
    moved without the committed sha moving with it, 2 when the kit or
    the declaration cannot be used. Needs no prover.

.PARAMETER UpdateAsset
    In step 7, rewrite `asset.json`'s `sha256` to the built one instead
    of checking it. The commit that moves a declared file moves it.

.PARAMETER AssetOutDir
    Where step 7 writes the archive. Default `proofs/obj/asset/`
    (gitignored). A consumer's offline path builds here and hands the
    file to its own leg, which verifies the sha all the same.

.PARAMETER KitAsset
    The pinned kit asset as a local file instead of the pin's `url` (or
    `$env:FUARAN_PROOFS_KIT_ASSET`): the OFFLINE path. Its sha256 is
    verified against `proofs-kit.json` all the same, so an override can
    only ever be the pinned kit, delivered another way.
#>
[CmdletBinding()]
param(
    [int] $Runs = 1,
    [switch] $SkipHost,
    [string] $FStarHome,
    [switch] $AssetOnly,
    [switch] $UpdateAsset,
    [string] $AssetOutDir,
    [string] $KitAsset
)

$ErrorActionPreference = "Stop"

# Paths a caller passes are the CALLER's, so they resolve before the
# location moves.
$callerDir = (Get-Location -PSProvider FileSystem).ProviderPath
if (-not $KitAsset) { $KitAsset = $env:FUARAN_PROOFS_KIT_ASSET }
if ($KitAsset) { $KitAsset = [System.IO.Path]::GetFullPath($KitAsset, $callerDir) }
if ($AssetOutDir) { $AssetOutDir = [System.IO.Path]::GetFullPath($AssetOutDir, $callerDir) }

Set-Location $PSScriptRoot

$repoRoot = Split-Path -Parent $PSScriptRoot
$pin = Get-Content (Join-Path $PSScriptRoot "fstar-pin.json") -Raw | ConvertFrom-Json

# --- The modules -----------------------------------------------------
#
# One entry per proved model, in the order they landed. `Hosts` are
# its differential hosts. In each, `List` is the name of a TOP-LEVEL
# Expecto list, which every case under it carries as a prefix whatever
# separator Expecto joins names with — a filter that guesses the
# separator wrong matches nothing and reports success, so the shape
# that cannot guess wrong is the one used here. `MinCases` is the
# number of cases that list declares, asserted after the run for the
# reason step 6 gives. `Project` is the test project (under tests/)
# that holds the list. A later proof phase APPENDS its entry here.
#
# fuaran#2017: the first host of every module is at the toy witness, in
# `Fuaran.Program.Tests`, which reaches no UI type — the host the
# claims in proofs.json name. A UI-witness host follows where the
# model also describes the UI adapters' code; it leaves with them.

$modules = @(
    @{
        Name         = "BoundedFold"
        Source       = "BoundedFold.fst"
        Oracle       = "oracle/BoundedFold.fs"
        Hosts        = @(
            @{ Project = "Fuaran.Program.Tests"; List = "Phase 1715 - the proved bounded fold as oracle at the toy witness"; MinCases = 11
               Subject = "the generic fold at the toy witness: a corpus naming every view shape, refusal, flow shape and iteration, an answering placement, and the specification's driver-semantics-toy family" }
        )
    }
    @{
        Name         = "Budget"
        Source       = "Budget.fst"
        Oracle       = "oracle/Budget.fs"
        Hosts        = @(
            @{ Project = "Fuaran.Program.Tests"; List = "Phase 1716 - the proved budget as oracle at the toy witness"; MinCases = 13
               Subject = "the generic pricing at the toy witness: fans, chains and nodes past the counting cap at every ceiling around their cost, and the cascade cost of every action shape the core accepts - the three flow shapes nested, and at the saturation bound" }
        )
    }
    @{
        Name         = "Staging"
        Source       = "Staging.fst"
        Oracle       = "oracle/Staging.fs"
        Hosts        = @(
            @{ Project = "Fuaran.Program.Tests"; List = "Phase 1717 - the proved staging as oracle at the toy witness"; MinCases = 14
               Subject = "the handler loop's and the durable interpreter's staging shapes, every plan-phase halt, the op performer and the op-channel guard, at every failure position of a scripted performer, against Handler.runWith at the toy witness" }
            @{ Project = "Fuaran.Program.Tests"; List = "Phase 1980 - the proved durable replay as oracle at the toy witness"; MinCases = 13
               Subject = "every journal shape the crash fixtures leave, against Durable.runWith at the toy witness, with three go-red bends" }
            @{ Project = "Fuaran.Program.Tests"; List = "Phase 2165 - the durable tier at the toy witness: the entry read, the prefix, per-kind facets and composed contracts"; MinCases = 85
               Subject = "the plan's entry read journaled, served on resume and refused naming the read, the extracted entry_read beside the reader runReading hands a witness over six journal shapes with a go-red bend, the op prefix at the performer and the contract, per-kind facets, composed contracts" }
            @{ Project = "Fuaran.Program.Tests"; List = "Phase 2212 - the staged read and the report as oracle at the toy witness"; MinCases = 4
               Subject = "the staged read journaled at its ordinal and served on resume beside Durable.run over the staged-read corpus, an undecodable query record refused at the read, and the extracted journal_finding beside the durable recorder over nine journal shapes with a go-red bend" }
        )
    }
    @{
        Name         = "EffectGate"
        Source       = "EffectGate.fst"
        Oracle       = "oracle/EffectGate.fs"
        Hosts        = @(
            @{ Project = "Fuaran.Program.Tests"; List = "Phase 1759 - the proved effect gate as oracle at the toy witness"; MinCases = 14
               Subject = "the registry shapes and the 441 generated triples, the go-red lookup-before-gate mutant, the op-contract wrapper and the keyed op-contract handler host with its durable reading, at the toy witness" }
        )
    }
    @{
        Name         = "Undo"
        Source       = "Undo.fst"
        Oracle       = "oracle/Undo.fs"
        Hosts        = @(
            @{ Project = "Fuaran.Program.Tests"; List = "Phase 1977 - the proved undo as oracle at the toy witness"; MinCases = 9
               Subject = "the staging corpus and the undo cases undone, at the toy witness and at a composition classing relabels compensable and one-way, with a go-red wrong class" }
        )
    }
)

function Write-Step {
    param([string] $Text)
    Write-Host ""
    Write-Host "=== $Text" -ForegroundColor Cyan
}

function Fail {
    param([string] $Text)
    Write-Host ""
    Write-Host "PROOF LEG FAILED: $Text" -ForegroundColor Red
    exit 1
}

# --- 7. The release asset (Phase 2383) --------------------------------
#
# Defined before step 1 so `-AssetOnly` can run it with no prover. The
# builder is the proof kit's, never a second one: the kit asset carries
# `kit/build-kit-asset.ps1` (fuaran-core D245), so the kit is pinned in
# proofs-kit.json, verified by sha256 BEFORE anything is unpacked, and
# the builder runs from the unpacked asset over asset.json. Its exit
# code is this step's: 1 is a sha that moved, 2 a declaration (or here,
# a kit) that cannot be used.

function Stop-Asset {
    param([string] $Text, [int] $Code)
    Write-Host ""
    Write-Host "PROOF LEG FAILED (release asset): $Text" -ForegroundColor Red
    exit $Code
}

function Invoke-ReleaseAsset {
    $kitPinFile = Join-Path $PSScriptRoot "proofs-kit.json"
    $kitPin = Get-Content $kitPinFile -Raw | ConvertFrom-Json

    if ($kitPin.kind -ne "proofsKitPin" -or -not $kitPin.asset -or -not $kitPin.url -or $kitPin.sha256 -notmatch '^[0-9a-f]{64}$') {
        Stop-Asset "$kitPinFile is not a kit pin (kind proofsKitPin, kit, asset, url, a 64-hex sha256)." 2
    }

    $kitRoot = Join-Path $PSScriptRoot "obj/kit"
    New-Item -ItemType Directory -Force -Path $kitRoot | Out-Null
    $archive = Join-Path $kitRoot $kitPin.asset

    if ($KitAsset) {
        if (-not (Test-Path $KitAsset -PathType Leaf)) { Stop-Asset "the local kit asset '$KitAsset' does not exist." 2 }
        $kitSource = $KitAsset
        # The cache itself is a legitimate local file to name; it is verified below like any other.
        if ($KitAsset -ne $archive) { Copy-Item $KitAsset $archive -Force }
    }
    else {
        $kitSource = $kitPin.url
        $held = (Test-Path $archive) -and (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant() -eq $kitPin.sha256

        if (-not $held) {
            try { Invoke-WebRequest -Uri $kitPin.url -OutFile $archive -MaximumRedirection 5 }
            catch { Stop-Asset "could not download the pinned kit asset from $($kitPin.url): $($_.Exception.Message). Offline, pass -KitAsset <file>." 2 }
        }
    }

    $kitSha = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()

    if ($kitSha -ne $kitPin.sha256) {
        Remove-Item $archive -Force -ErrorAction SilentlyContinue
        Stop-Asset "REFUSED the kit asset from ${kitSource}: its sha256 is $kitSha, the pin ($kitPinFile) is $($kitPin.sha256). Nothing was unpacked." 2
    }

    # Unpacked fresh per invocation, so the builder that runs is exactly
    # the verified bytes.
    $kit = Join-Path $kitRoot "run-$PID"
    Remove-Item $kit -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $kit | Out-Null
    [System.Formats.Tar.TarFile]::ExtractToDirectory($archive, $kit, $false)
    Write-Host "    kit $($kitPin.kit) ($($kitPin.asset), sha256 $kitSha) from $kitSource"

    $builder = Join-Path $kit "kit/build-kit-asset.ps1"
    if (-not (Test-Path $builder)) { Stop-Asset "the pinned kit asset carries no kit/build-kit-asset.ps1." 2 }

    $manifest = Join-Path $PSScriptRoot "asset.json"
    $outDir = if ($AssetOutDir) { $AssetOutDir } else { Join-Path $PSScriptRoot "obj/asset" }
    $mode = if ($UpdateAsset) { @{ Update = $true } } else { @{ Check = $true } }

    # `&` and not `.`: the builder ends in `exit`, which a dot-source would
    # make this script's exit, leaving the unpacked kit behind.
    & $builder -Manifest $manifest -ShaFile $manifest -ShaPath "sha256" -OutDir $outDir @mode
    $code = $LASTEXITCODE
    Remove-Item $kit -Recurse -Force -ErrorAction SilentlyContinue

    if ($code -ne 0) { Stop-Asset "the asset builder exited $code (1: a declared file moved without asset.json's sha256 moving with it; 2: a declaration it cannot build from)." $code }
}

if ($AssetOnly) {
    Write-Step "7/7  The release asset (-AssetOnly: no prover)"
    Invoke-ReleaseAsset
    Write-Host ""
    Write-Host "RELEASE ASSET GREEN — built from asset.json, $(if ($UpdateAsset) { 'its sha256 recorded there' } else { 'identical to the sha256 it commits' })." -ForegroundColor Green
    exit 0
}

# --- 1. Resolve the pinned prover ------------------------------------

Write-Step "1/7  Resolving the pinned prover ($($pin.version), Z3 $($pin.z3version))"

# Windows only for now, and that is declared rather than assumed: the
# pin's linux-x64 entry carries an EMPTY sha256 because nothing has run
# this leg on Linux, and a hash recorded as if it were verified is worse
# than an absent one. The CI job runs windows-latest for this reason.
$platformKey =
    if ($IsWindows) { "windows-x64" }
    elseif ($IsLinux) { "linux-x64" }
    else { $null }

if (-not $platformKey) {
    Fail "no pinned F* asset for this platform. The pin declares: $($pin.platforms.PSObject.Properties.Name -join ', ')."
}

$platform = $pin.platforms.$platformKey

$fstarExe = $null

if ($FStarHome) {
    $fstarExe = Join-Path $FStarHome "bin/fstar.exe"
    if (-not (Test-Path $fstarExe)) { $fstarExe = Join-Path $FStarHome "bin/fstar" }
    if (-not (Test-Path $fstarExe)) { Fail "-FStarHome '$FStarHome' has no bin/fstar(.exe)." }
    Write-Host "    using -FStarHome $FStarHome"
}
elseif ($env:FSTAR_HOME) {
    $fstarExe = Join-Path $env:FSTAR_HOME "bin/fstar.exe"
    if (-not (Test-Path $fstarExe)) { $fstarExe = Join-Path $env:FSTAR_HOME "bin/fstar" }
    if (-not (Test-Path $fstarExe)) { Fail "`$env:FSTAR_HOME '$($env:FSTAR_HOME)' has no bin/fstar(.exe)." }
    Write-Host "    using `$env:FSTAR_HOME $($env:FSTAR_HOME)"
}
else {
    $home_ = Join-Path $PSScriptRoot ".fstar"
    $candidate = Join-Path $home_ $platform.bin

    if (-not (Test-Path $candidate)) {
        if (-not $platform.sha256) {
            Fail "the pin declares no verified hash for $platformKey, so this script will not download it. Install F* $($pin.version) yourself and pass -FStarHome, or run this leg on a platform the pin has verified."
        }

        Write-Host "    downloading $($platform.asset) (this is a one-off; it lands in proofs/.fstar/, which is gitignored)"
        New-Item -ItemType Directory -Force -Path $home_ | Out-Null
        $archive = Join-Path $home_ $platform.asset

        try {
            Invoke-WebRequest -Uri $platform.url -OutFile $archive -MaximumRedirection 5
        }
        catch {
            Fail "could not download the pinned release: $($_.Exception.Message)"
        }

        $actual = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLower()

        if ($actual -ne $platform.sha256.ToLower()) {
            Remove-Item $archive -Force -ErrorAction SilentlyContinue
            Fail "downloaded archive hash $actual does not match the pin ($($platform.sha256)). Refusing to use it."
        }

        Write-Host "    hash verified: $actual"

        if ($platform.asset.EndsWith(".zip")) {
            Expand-Archive -Path $archive -DestinationPath $home_ -Force
        }
        else {
            tar -xzf $archive -C $home_
        }

        Remove-Item $archive -Force -ErrorAction SilentlyContinue
    }

    $fstarExe = $candidate
    if (-not (Test-Path $fstarExe)) { Fail "the extracted release has no $($platform.bin)." }
}

$reported = (& $fstarExe --version) -join " "
Write-Host "    $reported"

if ($reported -notmatch [regex]::Escape($pin.version.TrimStart("v"))) {
    Write-Host "    WARNING: this is NOT the pinned release ($($pin.version)). A green run here is a claim about THIS prover." -ForegroundColor Yellow
}

# --- 2..4. Check, extract, byte-diff — per module ---------------------

$cacheDir = Join-Path $PSScriptRoot ".cache"
$extractDir = Join-Path $PSScriptRoot ".extract"

$checkFlags = @($pin.flags.check)
$extractFlags = @($pin.flags.extract)
$quakeFlags = @($pin.flags.quake)

$moduleNames = ($modules | ForEach-Object { $_.Name }) -join ", "

for ($run = 1; $run -le $Runs; $run++) {
    Write-Step "2/7  Checking $moduleNames (run $run of $Runs, COLD cache$(if ($Runs -gt 1) { ', --quake 3' }))"

    # Cold every run, deliberately. A warm `.checked` file is F* telling
    # you it already believed this, which is exactly the thing a repeat
    # run exists not to take on trust.
    Remove-Item $cacheDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null

    foreach ($module in $modules) {
        Write-Host "    --- $($module.Source)"
        $fstarArgs = @("--cache_dir", $cacheDir) + $checkFlags
        if ($Runs -gt 1) { $fstarArgs += $quakeFlags }
        $fstarArgs += $module.Source

        & $fstarExe @fstarArgs
        if ($LASTEXITCODE -ne 0) { Fail "$($module.Source) did not check (run $run of $Runs, exit $LASTEXITCODE)." }
    }
}

Write-Step "3/7  Extracting $moduleNames to F#"

Remove-Item $extractDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $extractDir | Out-Null

# Extraction refuses on an unchecked module ("Cross-module inlining
# expects all modules to be checked first"), which is why this is a
# second invocation against the cache step 2 populated rather than one
# combined pass.
foreach ($module in $modules) {
    Write-Host "    --- $($module.Source)"
    $fstarArgs = @("--cache_dir", $cacheDir, "--odir", $extractDir) + $checkFlags + $extractFlags + @("--extract", $module.Name, $module.Source)
    & $fstarExe @fstarArgs
    if ($LASTEXITCODE -ne 0) { Fail "extraction of $($module.Source) failed (exit $LASTEXITCODE)." }
}

Write-Step "4/7  Byte-diffing each extraction against its committed oracle"

foreach ($module in $modules) {
    $fresh = Join-Path $extractDir "$($module.Name).fs"
    $committed = Join-Path $PSScriptRoot $module.Oracle

    if (-not (Test-Path $fresh)) { Fail "the extractor produced no $($module.Name).fs." }
    if (-not (Test-Path $committed)) { Fail "no committed oracle at $($module.Oracle). Copy the fresh extraction there and commit it:  Copy-Item '$fresh' '$committed'" }

    $freshHash = (Get-FileHash $fresh -Algorithm SHA256).Hash.ToLower()
    $committedHash = (Get-FileHash $committed -Algorithm SHA256).Hash.ToLower()

    Write-Host "    --- $($module.Oracle)"
    Write-Host "    fresh     sha256:$freshHash"
    Write-Host "    committed sha256:$committedHash"

    if ($freshHash -ne $committedHash) {
        Write-Host ""
        Write-Host "    The committed oracle is not what the prover produced. Diff:" -ForegroundColor Yellow
        Compare-Object (Get-Content $committed) (Get-Content $fresh) |
            Select-Object -First 40 |
            Format-Table -AutoSize |
            Out-String |
            Write-Host

        Fail "$($module.Oracle) is stale. Copy the fresh extraction over it and commit the two together:  Copy-Item '$fresh' '$committed'"
    }

    Write-Host "    identical" -ForegroundColor Green
}

# --- 5. Build the oracle ---------------------------------------------

Write-Step "5/7  Building the oracle project"

& dotnet build (Join-Path $PSScriptRoot "oracle/Fuaran.Program.Proofs.Oracle.fsproj") --nologo -v q
if ($LASTEXITCODE -ne 0) { Fail "a committed extraction does not compile (exit $LASTEXITCODE)." }

# --- 6. The differential hosts ---------------------------------------

if ($SkipHost) {
    Write-Step "6/7  Differential hosts SKIPPED (-SkipHost)"
}
else {
    Write-Step "6/7  Running the differential hosts"

    # One build per DISTINCT host project, before any host runs — so a
    # host project that does not build fails the leg before a module's
    # cases are read as a count, and so a project two modules share is
    # built once.
    foreach ($hostProject in ($modules | ForEach-Object { $_.Hosts } | ForEach-Object { $_.Project } | Select-Object -Unique)) {
        $testProject = Join-Path $repoRoot "tests/$hostProject/$hostProject.fsproj"
        & dotnet build $testProject --nologo -v q
        if ($LASTEXITCODE -ne 0) { Fail "$hostProject did not build (exit $LASTEXITCODE)." }
    }

    foreach ($module in $modules) {
        foreach ($hostEntry in $module.Hosts) {
            Write-Host "    --- $($module.Name) over $($hostEntry.Subject)"

            $dll = Join-Path $repoRoot "tests/$($hostEntry.Project)/bin/Debug/net10.0/$($hostEntry.Project).dll"
            if (-not (Test-Path $dll)) { Fail "no test assembly at $dll." }

            $output = & dotnet $dll --filter $hostEntry.List 2>&1
            $exit = $LASTEXITCODE
            $output | ForEach-Object { Write-Host "    $_" }

            # A filter that matches nothing prints `0 tests run ... Success!`
            # and exits 0. So the COUNT is asserted, never the exit code alone
            # — the one shape in which this whole leg could report a green
            # over a suite that did not run.
            #
            # Strip ANSI first, and the reason is the same trap one level
            # down: Expecto colourises the count, so the bytes carry escape
            # sequences around the digits and a `(\d+)\s+tests run` regex over
            # the raw text matches NOTHING — reading as zero cases, from a run
            # that was green.
            $plain = [regex]::Replace((($output | ForEach-Object { "$_" }) -join "`n"), "\x1b\[[0-9;]*[A-Za-z]", "")

            $ran = if ($plain -match '(\d+)\s+tests run') { [int]$Matches[1] } else { -1 }

            if ($ran -lt 0) { Fail "could not read a case count out of the $($module.Name) host's output." }

            if ($exit -ne 0) { Fail "the $($module.Name) differential host reported failures (exit $exit)." }
            if ($ran -lt $hostEntry.MinCases) { Fail "the $($module.Name) differential host ran $ran case(s); its list declares at least $($hostEntry.MinCases). A filter that matches nothing reports success, so this is checked rather than trusted." }

            Write-Host "    $ran case(s) ran, all green" -ForegroundColor Green
        }
    }
}

# --- 7. The release asset --------------------------------------------

Write-Step "7/7  Building the release asset and holding it to asset.json"
Invoke-ReleaseAsset

Write-Host ""
Write-Host "PROOF LEG GREEN — $($pin.version), $Runs cold check(s) of $($modules.Count) module(s), every extraction identical to its committed oracle, the release asset identical to its committed sha256." -ForegroundColor Green
exit 0
