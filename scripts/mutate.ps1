<#
.SYNOPSIS
    Checks that tests notice a defect: puts each defect into a copy of the code and runs the tests against it.

.DESCRIPTION
    The defects come from a JSON file, a list of:

        { "name": "no floor", "file": "NitroLite.Core/ManualFanFloor.cs", "find": "...", "replace": "..." }

    "find" must occur exactly once in the file. Line ends do not matter. "tests" may name other test classes than -Tests
    for that one defect.

    The working tree is never touched: the sources are mirrored to a folder under %TEMP% that later runs reuse. Only the
    project a defect is in is compiled, and its assembly is put into a copy of the built tests. That is only right while
    the assembly looks the same from outside, so a defect that changes its reference assembly gets a full build instead.
    Compiling is done one at a time, because it uses every core; the tests, which mostly wait, run -Jobs at a time.

    Tests that time things can fail only because other tests run beside them. So when a defect was killed, the code
    without any defect is tested -Jobs times at once as well, and a test that fails there counts for nothing. That makes
    a false KILLED unlikely, not impossible: look at which test failed.

    A test that reads the repository's source files does not see the defect it is run for, and may see the one being
    compiled at that moment. Give such a test -Jobs 1, and do not take its word for a defect.

    KILLED    a test failed, which is what should happen
    SURVIVED  every test passed: nothing notices this defect
    TIMEOUT   the tests did not finish in five times their normal time plus a minute
    UNSURE    only tests failed that also fail without the defect under the same load
    ERROR     the defect could not be tried: the text was not found once, it does not compile, or no test ran

    The exit code is 0 only when every defect was killed or timed out.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\mutate.ps1 -Mutations defects.json -Tests FanSafetyTests,AuditG1Tests
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Mutations,
    [Parameter(Mandatory)][string[]]$Tests,
    [ValidateRange(1, 16)]
    [int]$Jobs = [Math]::Max(1, [Math]::Min(4, [int][Math]::Floor([Environment]::ProcessorCount / 4)))
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$clock = [Diagnostics.Stopwatch]::StartNew()

$root = Split-Path -Parent $PSScriptRoot
$defects = @(Get-Content $Mutations -Raw -Encoding UTF8 | ConvertFrom-Json | ForEach-Object { $_ })
if ($defects.Count -eq 0) { throw "$Mutations lists no defects." }

# One folder per working tree, so two trees do not build over each other, and one run at a time in it.
$md5 = [Security.Cryptography.MD5]::Create()
$id = [BitConverter]::ToString($md5.ComputeHash([Text.Encoding]::UTF8.GetBytes($root.ToLowerInvariant()))).Replace('-', '').Substring(0, 8)
$copy = Join-Path ([IO.Path]::GetTempPath()) "nitrolite-mutate-$id"
New-Item -ItemType Directory -Path $copy -Force | Out-Null
try { $lock = [IO.File]::Open("$copy.lock", 'OpenOrCreate', 'ReadWrite', 'None') }
catch { throw "Another mutate.ps1 is running for $root." }

function Invoke-Robocopy([string[]]$Arguments) {
    & robocopy @Arguments /NFL /NDL /NJH /NJS /NP /R:2 /W:1 | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code ${LASTEXITCODE}: $Arguments" }
}

function Build([string]$Project, [string[]]$More) {
    $ErrorActionPreference = 'Continue'   # Windows PowerShell turns a line on a program's error stream into an exception.
    $output = & dotnet build (Join-Path $copy $Project) -c Release --nologo -v q -p:RunAnalyzers=false -p:TreatWarningsAsErrors=false @More 2>&1
    if ($LASTEXITCODE -eq 0) { return $null }
    $line = $output | Where-Object { "$_" -match 'error' } | Select-Object -First 1
    return "does not compile: $line"
}

function Start-Tests([string]$Folder, [string]$Classes, [string]$Name) {
    $filter = @($Classes -split '[,\s]+' | Where-Object { $_ } | ForEach-Object { "FullyQualifiedName~.$_." }) -join '|'
    $log = Join-Path $copy "logs\$Name"
    $arguments = "test `"$Folder\NitroLite.Tests.dll`" --nologo --logger `"trx;LogFileName=$Name.trx`" --results-directory `"$copy\logs`" --filter `"$filter`""
    $process = Start-Process dotnet -ArgumentList $arguments -PassThru -WindowStyle Hidden -WorkingDirectory $copy `
        -RedirectStandardOutput "$log.out" -RedirectStandardError "$log.err"
    $null = $process.Handle   # Windows PowerShell loses the exit code unless the handle was read while it ran.
    return $process
}

function Stop-Tests($Process) {
    $ErrorActionPreference = 'Continue'   # See Build: taskkill complains when the process has just ended.
    & taskkill /PID $Process.Id /T /F 2>&1 | Out-Null
    $Process.WaitForExit()
}

function Read-Tests([string]$Name) {
    $trx = Join-Path $copy "logs\$Name.trx"
    $read = @{ Ran = 0; Failed = @() }
    if (-not (Test-Path $trx)) { return $read }
    $run = New-Object Xml.XmlDocument
    $run.Load($trx)
    foreach ($result in $run.GetElementsByTagName('UnitTestResult')) {
        switch ($result.GetAttribute('outcome')) {
            'Passed' { $read.Ran++ }
            'NotExecuted' { }
            default { $read.Ran++; $read.Failed += $result.GetAttribute('testName') -replace '^NitroLite\.Tests\.', '' }
        }
    }
    return $read
}

$testProject = 'NitroLite.Tests\NitroLite.Tests.csproj'
$built = Join-Path $copy 'NitroLite.Tests\bin\Release\net10.0-windows'

try {
    # Everything the build and the tests read. bin and obj stay in the copy, which is what makes the next run quick.
    Get-ChildItem $root -Directory | Where-Object { $_.Name -match '^(NitroLite\..+|packaging|scripts|wiki|docs|tools|third-party)$' } |
        ForEach-Object { Invoke-Robocopy @($_.FullName, (Join-Path $copy $_.Name), '/MIR', '/XD', 'bin', 'obj', 'node_modules') }
    if (Test-Path "$root\.github") { Invoke-Robocopy @("$root\.github", "$copy\.github", '/MIR') }
    Invoke-Robocopy @($root, $copy, '/LEV:1', '/XF', '.git')
    if (Test-Path "$copy\logs") { Remove-Item "$copy\logs" -Recurse -Force }
    New-Item -ItemType Directory -Path "$copy\logs" -Force | Out-Null

    # The assembly of a project that held a defect still holds it, and is newer than the source file put back with its
    # own date, so the build would keep it. The list is written before the defect is, so it also covers a run that
    # was killed halfway.
    $touched = "$copy\touched.txt"
    if (Test-Path $touched) {
        Get-Content $touched | Sort-Object -Unique | ForEach-Object {
            Get-ChildItem "$copy\$_\obj\Release" -Filter "$_.dll" -Recurse | Remove-Item -Force
        }
    }

    $problem = Build $testProject @()
    if ($problem) { throw "The code without any defect $problem" }
    if (Test-Path $touched) { Remove-Item $touched }

    $time = [Diagnostics.Stopwatch]::StartNew()
    $every = (@($Tests) + @($defects | Where-Object { $_.PSObject.Properties['tests'] } | ForEach-Object { $_.tests })) -join ','
    $process = Start-Tests $built $every 'baseline'
    $process.WaitForExit()
    $base = Read-Tests 'baseline'
    if ($process.ExitCode -ne 0 -or $base.Ran -eq 0) {
        throw "The tests have to pass without any defect first: $($base.Ran) ran, failed: $($base.Failed -join ', ')"
    }
    $limit = [int](5 * $time.Elapsed.TotalSeconds + 60)
    Write-Host ('Without a defect: {0} tests passed in {1:n0} s' -f $base.Ran, $time.Elapsed.TotalSeconds)

    $results = New-Object 'object[]' $defects.Count
    $running = New-Object 'System.Collections.Generic.List[object]'

    function Wait-ForSlot([int]$AtMost) {
        while ($running.Count -gt $AtMost) {
            foreach ($item in $running.ToArray()) {
                $late = $item.Clock.Elapsed.TotalSeconds -gt $limit
                if (-not $item.Process.HasExited -and -not $late) { continue }
                if ($late -and -not $item.Process.HasExited) { Stop-Tests $item.Process }
                $item.Process.WaitForExit()
                $read = Read-Tests $item.Name
                $results[$item.Index] = if ($read.Failed.Count -gt 0) { 'KILLED', $read.Failed }
                elseif ($late) { 'TIMEOUT', "not finished after $limit s" }
                elseif ($item.Process.ExitCode -eq 0 -and $read.Ran -gt 0) { 'SURVIVED', "$($read.Ran) tests passed" }
                else { 'ERROR', "exit code $($item.Process.ExitCode), $($read.Ran) tests ran; see $copy\logs\$($item.Name).out" }
                $null = $running.Remove($item)
                Remove-Item $item.Folder -Recurse -Force -ErrorAction SilentlyContinue
            }
            if ($running.Count -gt $AtMost) { Start-Sleep -Milliseconds 200 }
        }
    }

    for ($i = 0; $i -lt $defects.Count; $i++) {
        $defect = $defects[$i]
        $file = Join-Path $copy $defect.file
        $project = ($defect.file -split '[\\/]')[0]
        if (-not (Test-Path $file) -or -not (Test-Path "$copy\$project\$project.csproj") -or $project -eq 'NitroLite.Tests') {
            $results[$i] = 'ERROR', "$($defect.file) is not a source file of the application"; continue
        }

        $bytes = [IO.File]::ReadAllBytes($file)
        $text = [IO.File]::ReadAllText($file)
        $end = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
        $find = $defect.find.Replace("`r`n", "`n").Replace("`n", $end)
        $at = if ($find) { $text.IndexOf($find, [StringComparison]::Ordinal) } else { -1 }
        if ($at -lt 0 -or $text.IndexOf($find, $at + 1, [StringComparison]::Ordinal) -ge 0) {
            $results[$i] = 'ERROR', 'the text to find does not occur exactly once'; continue
        }
        $replace = $defect.replace.Replace("`r`n", "`n").Replace("`n", $end)

        $windows = (Get-Content "$copy\$project\$project.csproj" -Raw) -match '<TargetFrameworks?>[^<]*net10\.0-windows'
        $framework = if ($windows) { 'net10.0-windows' } else { 'net10.0' }
        $object = "$copy\$project\obj\Release\$framework"
        $outside = (Get-FileHash "$object\ref\$project.dll").Hash
        $folder = Join-Path $copy "NitroLite.Tests\bin\defect-$i\net10.0-windows"
        $full = $false
        Add-Content $touched $project
        try {
            [IO.File]::WriteAllText($file, $text.Substring(0, $at) + $replace + $text.Substring($at + $find.Length), (New-Object Text.UTF8Encoding $true))
            $problem = Build "$project\$project.csproj" @('--no-dependencies', '--no-restore', '-f', $framework)
            if (-not $problem) {
                $full = (Get-FileHash "$object\ref\$project.dll").Hash -ne $outside
                if ($full) { $problem = Build $testProject @('--no-restore') }
            }
            if (-not $problem) {
                Invoke-Robocopy @($built, $folder, '/MIR', '/MT:8')
                Copy-Item "$object\$project.dll" $folder -Force
            }
        }
        finally {
            [IO.File]::WriteAllBytes($file, $bytes)
        }

        # A full build left the defect in the other projects' output, so that is built again without it.
        if ($full) {
            $again = Build $testProject @('--no-restore')
            if ($again) { throw "The code without any defect $again" }
        }
        if ($problem) { $results[$i] = 'ERROR', $problem; continue }

        $classes = if ($defect.PSObject.Properties["tests"]) { $defect.tests } else { $Tests -join "," }
        Wait-ForSlot ($Jobs - 1)
        $running.Add([pscustomobject]@{
                Index = $i; Name = "defect-$i"; Folder = Split-Path $folder; Clock = [Diagnostics.Stopwatch]::StartNew()
                Process = Start-Tests $folder $classes "defect-$i"
            })
    }
    Wait-ForSlot 0

    if (@($results | Where-Object { $_[0] -eq 'KILLED' }).Count -gt 0) {
        $controls = @(for ($i = 0; $i -lt $Jobs; $i++) { Start-Tests $built $every "control-$i" })
        $until = [Diagnostics.Stopwatch]::StartNew()
        foreach ($control in $controls) {
            if (-not $control.WaitForExit([Math]::Max(1, [int](1000 * ($limit - $until.Elapsed.TotalSeconds))))) { Stop-Tests $control }
        }
        for ($i = 0; $i -lt $Jobs; $i++) {
            if ((Read-Tests "control-$i").Ran -eq 0) { Write-Warning "Control run $i gave no results, so the failing tests below were checked less well." }
        }
        $shaky = @(for ($i = 0; $i -lt $Jobs; $i++) { (Read-Tests "control-$i").Failed }) | Sort-Object -Unique
        if ($shaky) { Write-Host "Failed without any defect, so not counted: $($shaky -join ', ')" -ForegroundColor Yellow }
        for ($i = 0; $i -lt $results.Count; $i++) {
            if ($results[$i][0] -ne 'KILLED') { continue }
            $real = @($results[$i][1] | Where-Object { $_ -notin $shaky })
            $results[$i] = if ($real.Count -gt 0) { 'KILLED', "$($real.Count) failed: $(@($real | Select-Object -First 3) -join ', ')" }
            else { 'UNSURE', "only tests that also fail without it: $($results[$i][1] -join ', ')" }
        }
    }
}
finally {
    $lock.Dispose()
}

for ($i = 0; $i -lt $defects.Count; $i++) { Write-Host ('{0,-9} {1}: {2}' -f $results[$i][0], $defects[$i].name, $results[$i][1]) }
$bad = @($results | Where-Object { $_[0] -in 'SURVIVED', 'UNSURE', 'ERROR' }).Count
Write-Host ('{0} defects, {1} not caught or not tried: {2:n0} s' -f $defects.Count, $bad, $clock.Elapsed.TotalSeconds)
if ($bad -gt 0) { exit 1 }
exit 0
