#!/usr/bin/env bash
# One Helicopter Doors self-test run on a CWAN game copy, through ModdingToolkit's shared runner (tools/selftest/run.sh), which
# refuses while a game runs, parks every other plugin, snapshots the copy's saves and config and the real Steam saves,
# and puts everything back on any exit. Settings come from local.env at the repo root.
# Usage: [COPY=<copy dir>] [OUT=<out dir>] [CFG='...'] HelicopterDoorsSelfTest/run.sh [exe]   exe: "Wobbly Life.exe" (default, Steam)
# Builds the mod (against MOD_TOOLKIT_VERSION, the declared minimum) and the test (against TOOLKIT_VERSION, which must match KIT) first.
set -euo pipefail
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
[ -f "$repo/local.env" ] || { echo "Copy $repo/local.env.example to $repo/local.env and fill it in." >&2; exit 2; }
. "$repo/local.env"
[ "$(basename "${KIT:-}")" = ModdingToolkit.Testing.dll ] || { echo "KIT must be named ModdingToolkit.Testing.dll (BepInEx resolves the test's base class by file name): $KIT" >&2; exit 2; }
: "${TOOLKIT_REPO:?set TOOLKIT_REPO in local.env}" "${TK:?set TK in local.env}" "${KIT:?set KIT in local.env}" "${GAME_REF_COPY:?set GAME_REF_COPY in local.env}"
restore=()
[ -n "${NUGET_CONFIG:-}" ] && restore=(--configfile "$NUGET_CONFIG")
mod_tk="${MOD_TOOLKIT_VERSION:-0.4.5}"; test_tk="${TOOLKIT_VERSION:-0.4.7}"
dotnet restore "$repo/HelicopterDoors/HelicopterDoors.csproj" -p:ToolkitVersion="$mod_tk" "${restore[@]}" >/dev/null
dotnet build "$repo/HelicopterDoors/HelicopterDoors.csproj" -c Release -p:ToolkitVersion="$mod_tk" --no-restore -nologo -v q
test_props=(-p:WobblyLifeDir="$GAME_REF_COPY" -p:KitDll="$KIT")
dotnet restore "$repo/HelicopterDoorsSelfTest/HelicopterDoorsSelfTest.csproj" -p:ToolkitVersion="$test_tk" "${test_props[@]}" "${restore[@]}" >/dev/null
dotnet build "$repo/HelicopterDoorsSelfTest/HelicopterDoorsSelfTest.csproj" -c Release -p:ToolkitVersion="$test_tk" "${test_props[@]}" --no-restore -nologo -v q
out="${OUT:-$WORK/helicopterdoors-selftest/runs/$(date +%Y%m%d-%H%M%S)}"
mkdir -p "$out"
TK="$TK" KIT="$KIT" OUT="$out" TIMEOUT="${TIMEOUT:-1500}" \
  PLUGINS="HelicopterDoors=$repo/HelicopterDoors/bin/Release/net472/HelicopterDoors.dll" \
  EXPECT="${EXPECT:-PASS Helicopter Doors is on}" \
  bash "$TOOLKIT_REPO/tools/selftest/run.sh" cwan.helicopterdoorsselftest "$repo/HelicopterDoorsSelfTest/bin/Release/net472/HelicopterDoorsSelfTest.dll" "${1:-Wobbly Life.exe}"
