set -eu
exec 3>&1 > /tmp/lab.log 2>&1
stage=setup
trap 'echo "FAIL $stage" >&3' EXIT
bench=/fixture/Benchmarks/Musoq.DataSources.DotNetDiagnostics.Benchmarks.dll
capture() {
    output="$1"
    shift
    /tools/dotnet-trace collect --profile dotnet-sampled-thread-time --providers "Diagnostics-Workload:0xffff:5,Microsoft-Windows-DotNETRuntime:0x4004001C019:5,System.Runtime:0:4:EventCounterIntervalSec=1,System.Threading.Tasks.TplEventSource:0xC3:5" -o "$output.nettrace" -- dotnet "$bench" "$@" >/dev/null
}
verify() {
    stage=$scenario
    if ! dotnet "$bench" verify "$scenario" "$1" "$minimum" > result 2>&1; then
        grep -Eo 'Lost events|Incomplete measurement|Raw and indexed query results differ|Missing observation|Incomplete graph|Ownership path|Shared attribution|Cycle attribution|Expected regression missing' result | head -1 >&3 || true
        grep -E '^METRIC [0-9]+ [0-9]+$' result >&3 || true
        exit 1
    fi
    grep -E '^TRIAGE( [0-9]+){5}$' result >&3 || true
    scores=$(grep -E '^METRIC [0-9]+ [0-9]+$' result)
    echo "PASS $scenario $scores" >&3
}
suite=$1
selected=$2
ran=0
while read -r scenario count minimum; do
    [ "$selected" = all ] || [ "$selected" = "$scenario" ] || continue
    if [ "$suite" = Smoke ] && [ "$selected" = all ] && [ "$scenario" != Calibration ]; then continue; fi
    stage=$scenario
    ran=1
    for mode in control candidate; do
        capture "$mode" workload "$scenario" "$mode" "$count" </dev/null
    done
    verify "$count"
    rm control.nettrace candidate.nettrace control.midx candidate.midx
done < /cases.txt
if [ "$3" = heap ]; then
    while read -r scenario minimum; do
        [ "$selected" = all ] || [ "$selected" = "$scenario" ] || continue
        ran=1
        for mode in control candidate; do
            stage=checkpoint
            dotnet "$bench" hold "$scenario" "$mode" </dev/null &
            target=$!
            until [ -f ready ]; do kill -0 "$target"; sleep 0.1; done
            stage=collection
            timeout 45 /tools/dotnet-dump collect --type Heap -p "$target" -o "$mode.dmp" </dev/null
            touch done
            wait "$target"
            rm ready done
        done
        verify 0
        if [ "$scenario" = SharedGraph ] && [ "$selected" = all ]; then
            export MUSOQ_TEST_HEAP=/tmp/shared.dmp
            mv candidate.dmp "$MUSOQ_TEST_HEAP"
        else
            rm candidate.dmp
        fi
        rm control.dmp control.midx candidate.midx
    done < /heaps.txt
fi
[ "$ran" = 1 ]
if [ "$selected" != all ]; then
    trap - EXIT
    exit 0
fi
stage=trace
export MUSOQ_LAB_SUITE="$suite"
capture test 4 --async
capture slow 4 --async --slow
stage=benchmark
if [ "$suite" = Full ]; then capture b33 musoq; else capture b33 b33; fi
dotnet "$bench" index test.nettrace baseline.midx
dotnet "$bench" index slow.nettrace slow.midx
dotnet "$bench" report "$suite" > summary
for p in test.nettrace baseline.midx; do
    dotnet "$bench" measure "$p" gcPauses > timing
    grep -E '^SCAN (raw|index)( [0-9]+){6}$' timing >&3
done
grep -E '^TRIAGE( [0-9]+){5}$' summary >&3
stage=profile
capture profile 12 --async
dotnet "$bench" compare-profile profile.nettrace > profile.metrics
grep -E '^PROFILE (full|compact)\.midx( [0-9]+){6}$' profile.metrics >&3
rm profile.nettrace
stage=tests
coverage=$4
for project in Tests CommandLineArguments.Tests; do
    stage=$project
    dir=/fixture/$project
    set --
    if [ "$coverage" = coverage ]; then
        # The collector instruments a temporary copy. Keep the image read-only.
        cp -R "$dir" "/tmp/$project"
        dir=/tmp/$project
        assembly=Musoq.DataSources.DotNetDiagnostics
        if [ "$project" != Tests ]; then assembly=$assembly.CommandLineArguments; fi
        set -- --ResultsDirectory:"/tmp/coverage/$project" --collect:"XPlat Code Coverage" -- \
            "DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Include=[$assembly]*" \
            'DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Exclude=[Musoq.DataSources.DotNetDiagnostics.CommandLineArguments]Musoq.DataSources.DotNetDiagnostics.Reader.*' \
            DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.ExcludeAssembliesWithoutSources=None
    fi
    if ! dotnet vstest "$dir/Musoq.DataSources.DotNetDiagnostics.$project.dll" "$@" > result; then
        grep -Eo 'Failed [A-Za-z]+|line [0-9]+' result | head -6 >&3 || true
        exit 1
    fi
    grep -Eq 'Passed!.*Skipped: +0, Total: +[1-9]' result
    echo "$project $(grep -Eo 'Passed: +[0-9]+' result)" >&3
    if [ "$coverage" = coverage ]; then
        report=$(find "/tmp/coverage/$project" -name coverage.cobertura.xml -print -quit)
        grep -Eq 'lines-valid="[1-9]' "$report"
        grep -Eo '(lines|branches)-(covered|valid)="[0-9]+"' "$report" >&3
    fi
done

echo 'MUSOQ scenario compile_us execute_20_us sampled_bytes gc_overlap_us' >&3
grep -E '^MUSOQ B[0-9]{2}_[A-Za-z]+( [0-9]+){4}$' summary >&3
trap - EXIT
echo 'PASS integration' >&3
