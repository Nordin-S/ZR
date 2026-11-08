#!/usr/bin/env bash
# Hand gesture tests (Hands.cs with InputModes.cs), without Unity or a .NET SDK: compiled with the Roslyn compiler
# Unity ships and run on its .NET runtime, like KeyboardTests.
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
"$dotnet" "$unity/DotNetSdkRoslyn/csc.dll" -nologo -langversion:9 -nullable:disable -out:"$out/HandsTests.dll" \
	"${refs[@]}" "$here"/*.cs "$here"/../Assets/Scripts/Hands.cs "$here"/../Assets/Scripts/InputModes.cs
ver=$(basename "$fw")
cat > "$out/HandsTests.runtimeconfig.json" <<JSON
{ "runtimeOptions": { "tfm": "net${ver%.*}", "framework": { "name": "Microsoft.NETCore.App", "version": "$ver" } } }
JSON
exec "$dotnet" "$out/HandsTests.dll"
