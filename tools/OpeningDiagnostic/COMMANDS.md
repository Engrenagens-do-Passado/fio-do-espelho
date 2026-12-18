# Fio do Espelho opening checks

The opening check covers training and early campaign map candidates in the original PC release. Training and story routes stay separate until a recording identifies which route the player took.

## Build and run the synthetic tests

Use the .NET 9 SDK and a sibling checkout of [Demake Harness](https://github.com/Engrenagens-do-Passado/demake-harness). Run the commands from the game project's root in PowerShell. Set `$work` to a fresh private directory outside both repositories. In Sweet Storage environments, use the absolute path returned by your lease. The tests do not need a game installation.

~~~powershell
$project = (Get-Location).Path
$env:TEMP = $env:TMP = $env:TMPDIR = $work
$env:DOTNET_PROCESSOR_COUNT = '1'
dotnet build "tools/OpeningDiagnostic/OpeningDiagnostic.csproj" -c Release -m:1 --disable-build-servers --artifacts-path "$work/sdk"
$tool = "$work/sdk/bin/OpeningDiagnostic/release/OpeningDiagnostic.dll"
dotnet $tool self-test "$work/synthetic"
~~~

For a different checkout layout, add `"-p:Ue3HarnessRoot=$harnessRoot"` to the build and use that checkout's CLI project below. The project references the shared C# library in `helengine.demake.unreal3`.

## Check a local installation

~~~powershell
dotnet build ../demake-harness/src/Ue3Harness/Ue3Harness.csproj -c Release -m:1 --disable-build-servers --artifacts-path "$work/shared"
$harness = "$work/shared/bin/Ue3Harness/release/ue3-harness.dll"
dotnet $harness steam --app 17410
~~~

Set `$installation` to the absolute installation directory from the manifest. Check that the download is complete. Use a new output path for every run. A table scan with exit code 2 has gaps. Review the inventory before running the game-specific checks.

~~~powershell
dotnet $harness acervo --modo tabelas --raiz $project --alvos "$project/settings/source.json" --destino "$work/tables"
$inventory = "$work/tables/mirrors-edge.files.jsonl"
$rules = "$project/settings/opening-diagnostic.json"
dotnet $tool survey $installation $inventory $rules "$work/survey.json" 5
dotnet $tool inspect $installation $inventory $rules "$work/inspect.json" 5
dotnet $tool summarize "$work/inspect.json" 5
~~~

## Reading the results

The selection spans SP00, SP01 and training. This can include time trials and later areas. A player recording is needed to identify the selected route. Keep the video clock and the gameplay clock separate.

`survey` selects inventory candidates without reopening sources. `inspect` verifies file sizes, full source hashes and the exact version pair before opening the tables. Each selected inventory row needs `file`, `bytes` and `proof.Sha256`. The report preserves expanded hashes, export and signed import identities, class packages, qualified names, export hashes, byte ranges and reader provenance. The trailing limit from 0 to 50 affects only console output. `summarize` checks the stored totals. Repeat `inspect` to recheck source bytes.

A matched class is a candidate. Signed imports alone cannot establish transitive dependencies, execution order or event timing. Use the shared sequence query separately for objects with verified property offsets.

Exit code 0 indicates passing synthetic checks, 1 malformed input or a read or integrity failure, 2 unverified gameplay coverage, and 3 no matches. Tests cover a synthetic 536/43 table, signed imports, selection, path safety, malformed inventories, missing or changed sources, truncation and an adjacent incompatible version.

Keep personal reports, game files, inputs, recordings and build artifacts out of Git.
