#!/bin/sh
# Tests for ninjatrader/PropSimBubbles.cs under Mono, with stand-ins for the NinjaTrader types. The same
# trades also go through PropSimVelocity.cs, whose readings the bubbles have to match.
# Needs: mono-mcs, mono-runtime, libmono-system-componentmodel-dataannotations4.0-cil
set -e
here=$(cd "$(dirname "$0")" && pwd)
out=$(mktemp -d)
for f in PropSimBubbles PropSimVelocity; do tr -d '\r' < "$here/../../ninjatrader/$f.cs" > "$out/$f.cs"; done
mcs -langversion:5 -target:library -out:"$out/ind.dll" -r:System.ComponentModel.DataAnnotations.dll -r:System.Xml.dll "$here/stubs.cs" "$out/PropSimBubbles.cs" "$out/PropSimVelocity.cs"
mcs -out:"$out/harness.exe" -r:"$out/ind.dll" -r:System.Core.dll "$here/harness.cs"
cd "$out" && mono harness.exe
