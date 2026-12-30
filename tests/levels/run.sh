#!/bin/sh
# Tests for the full-size VWAP / DD centre, for errors never taking the lines off the chart, and for the
# trader's HP / MHP and RI from daily/chart-levels.json, in
# ninjatrader/PropSimLevels.cs under Mono, with stand-ins for the
# NinjaTrader types. Compares the current file with the version at git revision $1 (default HEAD~1 of the file).
# Needs: git, mono-mcs, mono-runtime, libmono-system-componentmodel-dataannotations4.0-cil
set -e
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../.." && pwd)
base=${1:-$(git -C "$repo" log -n 1 --format=%H -- ninjatrader/PropSimLevels.cs)~1}
out=$(mktemp -d)
# Mono on Linux knows the time zones by their IANA names only.
fix() { tr -d '\r' | sed -e 's/"Eastern Standard Time"/"America\/New_York"/g' -e 's/"GMT Standard Time"/"Europe\/London"/g'; }
fix < "$repo/ninjatrader/PropSimLevels.cs" > "$out/psl.cs"
git -C "$repo" show "$base:ninjatrader/PropSimLevels.cs" | fix > "$out/psl_old.cs"
mcs -langversion:5 -target:library -out:"$out/stubs.dll" -r:System.Xml.dll "$here/stubs.cs"
for v in psl psl_old; do
	mcs -langversion:5 -target:library -nowarn:649 -out:"$out/$v.dll" -r:"$out/stubs.dll" -r:System.ComponentModel.DataAnnotations.dll -r:System.Xml.dll "$out/$v.cs"
done
mcs -out:"$out/harness.exe" -r:"$out/stubs.dll" -r:System.Core.dll "$here/harness.cs"
export CHART_LEVELS="$repo/daily/chart-levels.json"
cd "$out" && mono harness.exe "$out/psl.dll" "$out/psl_old.dll"
