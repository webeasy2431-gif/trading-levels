#!/bin/sh
# Tests for ninjatrader/PropSimIceberg.cs under Mono, with stand-ins for the NinjaTrader types.
# Needs: mono-mcs, mono-runtime, libmono-system-componentmodel-dataannotations4.0-cil
set -e
here=$(cd "$(dirname "$0")" && pwd)
out=$(mktemp -d)
tr -d '\r' < "$here/../../ninjatrader/PropSimIceberg.cs" > "$out/PropSimIceberg.cs"
mcs -langversion:5 -target:library -out:"$out/ice.dll" -r:System.ComponentModel.DataAnnotations.dll -r:System.Xml.dll "$here/stubs.cs" "$out/PropSimIceberg.cs"
mcs -out:"$out/harness.exe" -r:"$out/ice.dll" -r:System.Core.dll "$here/harness.cs"
cd "$out" && mono harness.exe
