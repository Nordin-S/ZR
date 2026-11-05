#!/usr/bin/env bash
# The VR keyboard's engine tests (spec tests 1-14 that need no headset), without Unity or a .NET SDK: compiled with
# the Roslyn compiler Unity ships and run on its .NET runtime.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
unity=${UNITY_EDITOR_DATA:-$HOME/Unity/Hub/Editor/6000.3.27f1/Editor/Data}
dotnet=$unity/NetCoreRuntime/dotnet
fw=$(ls -d "$unity"/NetCoreRuntime/shared/Microsoft.NETCore.App/*/ | tail -1)
out=$here/bin
mkdir -p "$out"
refs=()
for dll in "$fw"*.dll; do
	case $(basename "$dll") in System.*|Microsoft.CSharp.dll|netstandard.dll|mscorlib.dll) refs+=("-r:$dll") ;; esac
done
"$dotnet" "$unity/DotNetSdkRoslyn/csc.dll" -nologo -langversion:9 -nullable:disable -out:"$out/KeyboardTests.dll" \
	"${refs[@]}" "$here"/*.cs "$here"/../Assets/Scripts/Keyboard/*.cs
ver=$(basename "$fw")
cat > "$out/KeyboardTests.runtimeconfig.json" <<JSON
{ "runtimeOptions": { "tfm": "net${ver%.*}", "framework": { "name": "Microsoft.NETCore.App", "version": "$ver" } } }
JSON
exec "$dotnet" "$out/KeyboardTests.dll" "$here/../Assets/Resources/Keyboard"
